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
using DeadCellsMultiplayerX.Contracts.Snapshots;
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
        LootPickedUpData? result = null;
        var hero = actor.Hero;
        try
        {
            using var heroContext = HeroContextScope.Enter(level.game, hero);
            var pickup = new LootPickedUpData { NetId = netId };
            if (entity is ItemDrop)
            {
                if (data.Item is not { } item || !TryEquip(actor, item, pickup, out var replaced))
                {
                    return HeroRejection.InvalidSlot;
                }
                result = pickup;
                if (replaced != null)
                {
                    _ = this.Spawn(level, new LootSpawnData
                    {
                        Kind = LootKind.Equipment, Item = replaced, Cx = entity.cx, Cy = entity.cy,
                    });
                }
            }
            else if (entity is NativePickup native)
            {
                var game = level.game;
                var beforeGold = game.data.money;
                var beforeCells = hero.cells;
                if (native is GenericCell)
                {
                    // The original cell reward also reads the magnet target for feedback.
                    native.magnetedTo = hero;
                }
                var previousPickup = this.committingNativePickup;
                this.committingNativePickup = (native, hero);
                try
                {
                    native.pickUp(hero);
                    pickup.ComboGold = data.Combo ? data.Amount : 0;
                    result = pickup;
                }
                finally
                {
                    this.committingNativePickup = previousPickup;
                    pickup.Gold = game.data.money - beforeGold;
                    pickup.Cells = hero.cells - beforeCells;
                    if (pickup.Gold > 0 || pickup.Cells > 0)
                    {
                        result = pickup;
                    }
                }
            }
            return result == null ? HeroRejection.UnsupportedKind : HeroRejection.None;
        }
        catch (Exception ex) when (result != null)
        {
            Logger.Error(ex, "Native loot effect failed after award commit: player={Player} loot={NetId}",
                actor.OwnerGuid, netId);
            return HeroRejection.None;
        }
        finally
        {
            if (result != null)
            {
                this.awards.Record(actor.OwnerGuid, result);
                this.UnregisterLoot(entity, netId, EntityDespawnReason.PickedUp);
            }
            this.claiming.Remove(netId);
            if (result != null)
            {
                if (!entity.destroyed)
                {
                    try
                    {
                        entity.destroy();
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(ex, "Picked-up native loot cleanup failed: loot={NetId}", netId);
                    }
                }
            }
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

        _ = actor.Inventory.EquipItem(slot, item);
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
        // A request may confirm the server's native decision. It never re-rolls or
        // inserts loot on behalf of a client.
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
