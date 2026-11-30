namespace DeadCellsMultiplayerX.Server.World.Loot;

using dc;
using dc.en;
using dc.en.inter;
using dc.en.loot;
using dc.pr;
using dc.tool;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Engine.Adapters.Loot;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Engine.Utilities;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using Serilog;
using NativePickup = dc.en.Loot;
using NativeGoldNugget = dc.en.inter.GoldNugget;

internal sealed partial class ServerLootRuntime : IDisposable
{
    private static readonly ILogger Logger = Log.ForContext<ServerLootRuntime>();
    private readonly ServerEntityRegistry entities;
    private readonly HookGroup hooks = new();
    private readonly NativeLootCapture capture = new();
    private readonly Dictionary<nint, (Level Level, ItemDrop Drop)> pendingRoomEquipment = [];
    private readonly HashSet<uint> claiming = [];
    private readonly Dictionary<uint, Level> nativeMobDrops = [];
    private readonly LootAwardLedger awards = new();
    private bool disposed;
    private List<GoldNuggetPosition> brokenGoldNuggets = [];

    public ServerLootRuntime(ServerEntityRegistry entities)
    {
        this.entities = entities;
        this.hooks.Subscribe(() => Hook_Level.updatedDelayedLoots += this.Hook_Level_updatedDelayedLoots,
            () => Hook_Level.updatedDelayedLoots -= this.Hook_Level_updatedDelayedLoots);
        this.capture.RegisterHooks(this.hooks);
        this.hooks.Subscribe(
            () => Hook_Level.attachRoomLoots += this.Hook_Level_attachRoomLoots,
            () => Hook_Level.attachRoomLoots -= this.Hook_Level_attachRoomLoots
        );
        this.hooks.Subscribe(() => Hook_Mob.onDie += this.Hook_Mob_onDie,
            () => Hook_Mob.onDie -= this.Hook_Mob_onDie);
        this.hooks.Subscribe(() => Hook_Mob.dropLoot += this.Hook_Mob_dropLoot,
            () => Hook_Mob.dropLoot -= this.Hook_Mob_dropLoot);
        this.hooks.Subscribe(() => Hook_ItemDrop.onActivate += this.Hook_ItemDrop_onActivate,
            () => Hook_ItemDrop.onActivate -= this.Hook_ItemDrop_onActivate);
        this.hooks.Subscribe(() => Hook_Entity.destroy += this.Hook_Entity_destroy,
            () => Hook_Entity.destroy -= this.Hook_Entity_destroy);
        this.hooks.Subscribe(() => Hook_GoldNugget.onDie += this.Hook_GoldNugget_onDie,
            () => Hook_GoldNugget.onDie -= this.Hook_GoldNugget_onDie);
        this.RegisterMagnetHooks();
    }

    public void RegisterRoomEquipment()
    {
        if (this.pendingRoomEquipment.Count == 0)
        {
            return;
        }
        var game = Game.Class.ME;

        foreach (var (pointer, (level, drop)) in this.pendingRoomEquipment)
        {
            if (drop.destroyed || !ReferenceEquals(drop._level, level) || !ReferenceEquals(level.game, game))
            {
                this.pendingRoomEquipment.Remove(pointer);
                continue;
            }
            if (!LevelUtils.ContainsSubLevel(game, level))
            {
                continue;
            }

            if (NativeLoot.Describe(drop) is { } data)
            {
                this.Register(drop, data);
            }
            this.pendingRoomEquipment.Remove(pointer);
        }
    }

    // Custom drops share the same native creation and entity replication as vanilla drops.
    public uint Spawn(Level level, LootSpawnData data)
    {
        if (NativeLoot.Create(level, data) is not { } entity)
        {
            return 0;
        }
        this.Register(entity, NativeLoot.Describe(entity) ?? data);
        entity.onDropAsLoot();
        return this.entities.TryGetNetId(entity, out var netId) ? netId : 0;
    }

    public bool HasNativeMobDrop(Level level, uint sourceNetId)
        => ReferenceEquals(this.nativeMobDrops.GetValueOrDefault(sourceNetId), level);

    public HeroRejection PickUp(ServerHero actor, Level level, uint netId)
    {
        if (!this.entities.TryGet(netId, out var entry) || entry.Kind != EntityKind.Loot
            || entry.Native is not ItemDrop item || entry.Descriptor is not ServerLootState state)
        {
            return HeroRejection.NotReady;
        }
        if (!ReferenceEquals(item._level, level) || !NativeLoot.IsInPickupRange(item, actor.Hero)
            || item.pickLocked || !item.item.isUsefulFor(actor.Hero))
        {
            return HeroRejection.InvalidRequest;
        }
        return this.CommitPickup(actor, item, state.Spawn, netId, level);
    }

    private HeroRejection CommitPickup(ServerHero actor, Entity entity, LootSpawnData data, uint netId, Level level)
    {
        if (!this.awards.CanRecord(actor.OwnerGuid) || !this.claiming.Add(netId))
        {
            return HeroRejection.NotReady;
        }
        using var claim = new PickupClaim(this, netId);
        var game = level.game;
        var hero = actor.Hero;
        using var heroContext = HeroContextScope.Enter(game, hero);
        var reward = new LootPickedUpData { NetId = netId };
        LootSpawnData? replacedEquipment = null;

        if (entity is NativePickup native)
        {
            this.CollectNativeReward(game, hero, native, data, reward);
        }
        else if (entity is ItemDrop equipment)
        {
            if (data.Item is not { } item || !TryEquip(actor, item, reward, out var replaced))
            {
                return HeroRejection.InvalidSlot;
            }
            if (replaced != null)
            {
                replacedEquipment = new LootSpawnData
                {
                    Kind = LootKind.Equipment,
                    Item = replaced,
                    Cx = equipment.cx,
                    Cy = equipment.cy,
                };
            }
        }
        else
        {
            return HeroRejection.UnsupportedKind;
        }

        if (this.disposed)
        {
            return HeroRejection.NotReady;
        }
        this.awards.Record(actor.OwnerGuid, reward);
        this.UnregisterLoot(entity, netId, EntityDespawnReason.PickedUp);
        if (!entity.destroyed)
        {
            entity.destroy();
        }
        if (replacedEquipment != null && !this.disposed)
        {
            _ = this.Spawn(level, replacedEquipment);
        }
        return HeroRejection.None;
    }

    private void CollectNativeReward(Game game, Hero hero, NativePickup loot, LootSpawnData data, LootPickedUpData reward)
    {
        var beforeGold = game.data.money;
        var beforeCells = hero.cells;
        if (loot is GenericCell)
        {
            loot.magnetedTo = hero;
        }

        this.committingNativePickup = (loot, hero);
        loot.pickUp(hero);

        reward.Gold = game.data.money - beforeGold;
        reward.Cells = hero.cells - beforeCells;
        reward.ComboGold = data.Combo ? data.Amount : 0;
    }

    private readonly struct PickupClaim(ServerLootRuntime owner, uint netId) : IDisposable
    {
        private readonly (NativePickup Loot, Hero Hero)? previousPickup = owner.committingNativePickup;

        public void Dispose()
        {
            owner.committingNativePickup = this.previousPickup;
            owner.claiming.Remove(netId);
        }
    }

    public List<LootAward> CollectPendingAwards() => this.awards.Collect();

    public List<GoldNuggetPosition> CollectBrokenGoldNuggets() => this.brokenGoldNuggets;

    public void AcknowledgeAwards(string player, long appliedAward)
        => this.awards.Acknowledge(player, appliedAward);

    public HeroRejection BreakGoldNugget(ServerHero actor, Level level, GoldNuggetRequestData request)
    {
        var key = LevelUtils.KeyOf(level);
        var position = new GoldNuggetPosition(key.LevelId, key.SubLevelIndex, request.Cx, request.Cy);
        if (this.brokenGoldNuggets.Contains(position))
        {
            return HeroRejection.None;
        }
        var hero = actor.Hero;
        if (System.Math.Abs((long)hero.cx - request.Cx) > 2 || System.Math.Abs((long)hero.cy - request.Cy) > 2
            || NativeLoot.FindGoldNugget(level, request.Cx, request.Cy) is not { } nugget
            || !NativeLoot.IsInPickupRange(nugget, hero))
        {
            return HeroRejection.InvalidRequest;
        }
        using var context = HeroContextScope.Enter(level.game, hero);
        nugget.onActivate(hero, false);
        return this.brokenGoldNuggets.Contains(position)
            ? HeroRejection.None : HeroRejection.ExecutionFailed;
    }

    private static bool TryEquip(ServerHero actor, ItemRef item, LootPickedUpData pickup, out ItemRef? replaced)
    {
        var inventory = actor.Hero.inventory;
        var weapon = item.Kind == (int)InventItemKind.Indexes.Weapon;
        var slots = weapon ? inventory.nbWeapons : inventory.nbActives;
        replaced = null;
        if (slots <= 0)
        {
            return false;
        }

        var slot = 0;
        for (var i = 0; i < slots; i++)
        {
            var current = weapon ? inventory.getEquippedWeaponOn(i) : inventory.getActiveOn(i);
            if (current == null)
            {
                slot = i;
                replaced = null;
                break;
            }
            if (i == 0)
            {
                replaced = ItemCodec.Collect(current);
            }
        }

        if (!actor.Inventory.EquipItem(slot, item))
        {
            return false;
        }
        actor.Loadout.RecordLootEquipment(slot, item);
        pickup.Item = item;
        pickup.Slot = slot;
        return true;
    }

    private void TrackNativeLoot(Entity entity)
    {
        if (NativeLoot.Describe(entity) is { } data)
        {
            this.Register(entity, data);
        }
    }

    private void Hook_Level_attachRoomLoots(Hook_Level.orig_attachRoomLoots orig, Level self)
        => this.capture.Run(self, () => orig(self), entity =>
        {
            if (!this.disposed && entity is ItemDrop drop && NativeLoot.IsPlainRoomEquipment(self, drop))
            {
                this.pendingRoomEquipment.TryAdd(drop.HashlinkPointer, (self, drop));
            }
        });

    private void Hook_Level_updatedDelayedLoots(Hook_Level.orig_updatedDelayedLoots orig, Level self)
        => this.capture.Run(self, () => orig(self), this.TrackNativeLoot);

    private void Hook_Mob_onDie(Hook_Mob.orig_onDie orig, Mob self)
    {
        var level = self._level;
        var registered = this.entities.TryGetNetId(self, out var sourceNetId);
        if (this.capture.Run(level, () => orig(self), this.TrackNativeLoot) && registered && level != null)
        {
            this.nativeMobDrops[sourceNetId] = level;
        }
    }

    private void Hook_Mob_dropLoot(Hook_Mob.orig_dropLoot orig, Mob self)
    {
        var level = self._level;
        var first = level?.newLoots?.length ?? 0;
        var registered = this.entities.TryGetNetId(self, out var sourceNetId);
        orig(self);

        if (registered && level?.newLoots?.length > first)
        {
            this.nativeMobDrops[sourceNetId] = level;
        }
    }

    private uint Register(Entity entity, LootSpawnData data, bool maySplit = true)
    {
        if (this.entities.TryGetNetId(entity, out var existing))
        {
            return existing;
        }
        NativeLoot.DisableEntityPickup(entity);
        if (entity is NativePickup loot && (loot.magnetedTo != null || loot.magneting))
        {
            NativeLoot.ResetMagnet(loot, data.CellScale);
        }
        var netId = this.entities.Register(EntityKind.Loot, entity, new ServerLootState(data, maySplit), entity._level);
        if (entity is NativePickup)
        {
            this.resourceIds.Add(netId);
        }
        return netId;
    }

    private bool Owns(Entity entity)
        => this.entities.TryGetNetId(entity, out var netId)
            && this.entities.TryGet(netId, out var entry) && entry.Kind == EntityKind.Loot;

    private void Hook_ItemDrop_onActivate(Hook_ItemDrop.orig_onActivate orig, ItemDrop self, Hero by, bool lp)
    {
        if (!this.Owns(self))
        {
            orig(self, by, lp);
        }
    }

    private void Hook_Entity_destroy(Hook_Entity.orig_destroy orig, Entity self)
    {
        orig(self);
        if (self.destroyed && self is ItemDrop)
        {
            this.pendingRoomEquipment.Remove(self.HashlinkPointer);
        }
        if (self.destroyed && this.entities.TryGetNetId(self, out var netId)
            && !this.claiming.Contains(netId) && this.entities.TryGet(netId, out var entry) && entry.Kind == EntityKind.Loot)
        {
            this.UnregisterLoot(self, netId, EntityDespawnReason.Removed);
        }
    }

    private void Hook_GoldNugget_onDie(Hook_GoldNugget.orig_onDie orig, NativeGoldNugget self)
    {
        var level = self._level;
        var key = LevelUtils.KeyOf(level);
        var position = new GoldNuggetPosition(key.LevelId, key.SubLevelIndex, self.cx, self.cy);
        if (level != null && !this.brokenGoldNuggets.Contains(position))
        {
            this.brokenGoldNuggets = [.. this.brokenGoldNuggets, position];
            this.capture.Run(level, () => orig(self), this.TrackNativeLoot);
        }
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }
        this.disposed = true;
        this.hooks.Dispose();
        this.pendingRoomEquipment.Clear();
        this.claiming.Clear();
        this.resourceIds.Clear();
        this.nativeMobDrops.Clear();
        this.awards.Clear();
        this.brokenGoldNuggets = [];
        foreach (var entry in this.entities.Entries.Where(entry => entry.Kind == EntityKind.Loot).ToArray())
        {
            if (entry.Native is Entity { destroyed: false } entity)
            {
                entity.destroy();
            }
        }
    }
}
