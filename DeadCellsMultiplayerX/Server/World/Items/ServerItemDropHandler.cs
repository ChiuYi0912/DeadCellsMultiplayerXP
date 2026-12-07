namespace DeadCellsMultiplayerX.Server.World.Items;

using dc;
using dc.en;
using dc.en.inter;
using dc.pr;
using dc.tool;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Entities;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Death;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Engine.Utilities;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Replication;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using MessagePack;

internal sealed class ServerItemDropHandler(ServerEntityRegistry entities) : ScopedEventReceiver, IServerEntityKindHandler, IOnMobDying
{
    private readonly ServerEntityRegistry entities = entities;
    private readonly HookGroup hooks = new();
    private readonly NativeDropCapture<ItemDrop> capture = new();
    private readonly Dictionary<nint, ItemDrop> pending = [];
    private readonly HashSet<uint> claimed = [];
    private readonly PickupAwardLedger<ItemDropPickedUpData> awards = new();

    public void RegisterHooks()
    {
        this.capture.RegisterHooks(this.hooks);
        this.hooks.Subscribe(
            () => Hook_Level.attachRoomLoots += this.Hook_Level_attachRoomLoots,
            () => Hook_Level.attachRoomLoots -= this.Hook_Level_attachRoomLoots);
        this.hooks.Subscribe(
            () => Hook_Level.initReload += this.Hook_Level_initReload,
            () => Hook_Level.initReload -= this.Hook_Level_initReload);
        this.hooks.Subscribe(
            () => Hook_Level.updatedDelayedLoots += this.Hook_Level_updatedDelayedLoots,
            () => Hook_Level.updatedDelayedLoots -= this.Hook_Level_updatedDelayedLoots);
        this.hooks.Subscribe(
            () => Hook_Entity.destroy += this.Hook_Entity_destroy,
            () => Hook_Entity.destroy -= this.Hook_Entity_destroy);
        this.hooks.Subscribe(
            () => Hook_Entity.dispose += this.Hook_Entity_dispose,
            () => Hook_Entity.dispose -= this.Hook_Entity_dispose);
        this.hooks.Subscribe(
            () => Hook_ItemDrop.onActivate += this.Hook_ItemDrop_onActivate,
            () => Hook_ItemDrop.onActivate -= this.Hook_ItemDrop_onActivate);
    }

    public EntityKind Kind => EntityKind.ItemDrop;

    public bool IsAlive(ServerEntityEntry entry) => entry.Native is ItemDrop { destroyed: false, _level: not null };

    public bool TryPrepareSpawn(ServerEntityEntry entry)
    {
        if (entry.Native is not ItemDrop { destroyed: false, initDone: true } drop)
        {
            return false;
        }
        var level = drop._level;
        if (level == null || entry.Descriptor is not ItemDropSpawnData data)
        {
            return false;
        }

        ServerEntityRegistry.UpdateLevel(entry, level);
        entry.Spawn.EntityData = MessagePackSerializer.Serialize(data);
        entry.SpawnSerialized = true;
        return true;
    }

    // The full snapshot lists live items for reconciliation. Their poses are initialized by the spawn.
    public EntityDynamic BuildDynamic(ServerEntityEntry entry, long serverTimeMs)
        => new() { NetId = entry.NetId, Kind = this.Kind, LevelId = entry.Spawn.LevelId, SubLevelIndex = entry.Spawn.SubLevelIndex };

    public void RegisterReadyDrops()
    {
        if (this.IsDisposed || this.pending.Count == 0)
        {
            return;
        }

        var game = Game.Class.ME;
        if (game is null)
        {
            return;
        }

        foreach (var (pointer, drop) in this.pending)
        {
            var level = drop.destroyed ? null : drop._level;
            if (level == null || !ReferenceEquals(level.game, game))
            {
                this.pending.Remove(pointer);
                continue;
            }
            if (!LevelUtils.ContainsSubLevel(game, level))
            {
                continue;
            }

            this.Register(drop);
            this.pending.Remove(pointer);
        }
    }

    public HeroRejection PickUp(ServerHero actor, Level level, ItemDropPickupData request)
    {
        var netId = request.NetId;
        if (this.IsDisposed || !this.entities.TryGet(netId, out var entry) || entry.Kind != this.Kind
            || entry.Native is not ItemDrop drop || entry.Descriptor is not ItemDropSpawnData spawn)
        {
            return HeroRejection.NotReady;
        }
        var hero = actor.Hero;
        if (!ReferenceEquals(drop._level, level) || !NativeItemDrop.IsInPickupRange(drop, hero)
            || drop.pickLocked || drop.longPressPickup != request.LongPress || !drop.item.isUsefulFor(hero))
        {
            return HeroRejection.InvalidRequest;
        }
        var inventory = hero.inventory;
        var weapon = spawn.Item.Kind == (int)InventItemKind.Indexes.Weapon;
        if (weapon && (NativeItemDrop.IsPairedWeapon(drop.item) || inventory.hasDualWeapon()))
        {
            return HeroRejection.UnsupportedKind;
        }
        var slot = request.Slot;
        if ((uint)slot >= (uint)(weapon ? inventory.nbWeapons : inventory.nbActives))
        {
            return HeroRejection.InvalidSlot;
        }
        var current = weapon ? inventory.getEquippedWeaponOn(slot) : inventory.getActiveOn(slot);
        var requiredReplacement = NativeItemDrop.FindRequiredReplacement(inventory, drop.item);
        if (current?.permanentId != request.ExpectedSlotItemId
            || (requiredReplacement != null && current?.HashlinkPointer != requiredReplacement.HashlinkPointer))
        {
            return HeroRejection.InvalidSlot;
        }
        if (!this.awards.CanRecord(actor.OwnerGuid) || !this.claimed.Add(netId))
        {
            return HeroRejection.NotReady;
        }

        using var claim = new PickupClaim(this.claimed, netId);
        using var context = HeroContextScope.Enter(level.game, hero);
        var replaced = current == null ? null : ItemCodec.Collect(current);
        if (!actor.Inventory.EquipItem(slot, spawn.Item))
        {
            return HeroRejection.InvalidSlot;
        }
        if (this.IsDisposed)
        {
            return HeroRejection.NotReady;
        }

        var x = drop.cx;
        var y = drop.cy;
        var awardId = this.awards.Record(actor.OwnerGuid, new ItemDropPickedUpData { Item = spawn.Item, Slot = slot, NetId = netId });
        actor.Loadout.RecordPickedUpEquipment(slot, spawn.Item, awardId);
        this.entities.Remove(drop, EntityDespawnReason.PickedUp);
        if (!drop.destroyed)
        {
            drop.destroy();
        }
        if (replaced is null || this.IsDisposed)
        {
            return HeroRejection.None;
        }

        var replacement = NativeItemDrop.Create(level, new ItemDropSpawnData { Cx = x, Cy = y, Item = replaced });
        if (replacement is not null)
        {
            this.Register(replacement);
            replacement.onDropAsLoot();
        }
        return HeroRejection.None;
    }

    public List<PickupAward<ItemDropPickedUpData>> CollectPendingAwards() => this.awards.Collect();

    public void AcknowledgeAwards(string player, long appliedAward) => this.awards.Acknowledge(player, appliedAward);

    private void Register(ItemDrop drop)
    {
        if (!this.IsDisposed && !drop.destroyed && !this.entities.TryGetNetId(drop, out _))
        {
            this.entities.Register(this.Kind, drop, NativeItemDrop.Describe(drop), drop._level);
        }
    }

    private void QueueDrop(ItemDrop drop)
    {
        if (!this.IsDisposed && NativeItemDrop.IsSharedEquipment(drop))
        {
            drop.pickOnTouch = false;
            this.pending.TryAdd(drop.HashlinkPointer, drop);
        }
    }

    private void Hook_Level_attachRoomLoots(Hook_Level.orig_attachRoomLoots orig, Level self)
    {
        var roomItems = new NativeRoomItemDrops(self.map);
        this.capture.Run(self, () => orig(self), drop =>
        {
            if (roomItems.Contains(drop))
            {
                this.QueueDrop(drop);
            }
        });
    }

    private void Hook_Level_initReload(Hook_Level.orig_initReload orig, Level self)
    {
        orig(self);
        if (this.IsDisposed)
        {
            return;
        }

        var map = self.map;
        if (map is null)
        {
            return;
        }
        var roomItems = new NativeRoomItemDrops(map);
        var saved = self.savedEntities;
        for (var i = 0; i < saved.length; i++)
        {
            if (saved.getDyn(i) is ItemDrop drop && roomItems.Contains(drop))
            {
                this.QueueDrop(drop);
            }
        }
    }

    private void Hook_Level_updatedDelayedLoots(Hook_Level.orig_updatedDelayedLoots orig, Level self)
    {
        if (this.capture.IsCapturing(self))
        {
            orig(self);
            return;
        }

        this.capture.Run(self, () => orig(self), this.QueueDrop);
    }

    void IOnMobDying.OnMobDying(MobDeathContext death)
    {
        if (!this.IsDisposed)
        {
            if (this.entities.AreMobDropsSuppressed(death.Mob))
            {
                death.CaptureEquipmentDrops(this.capture, static drop => drop.destroy());
                return;
            }
            death.CaptureEquipmentDrops(this.capture, drop =>
            {
                if (!this.IsDisposed && NativeItemDrop.IsSharedEquipment(drop))
                {
                    drop.pickOnTouch = false;
                    this.Register(drop);
                }
            });
        }
    }

    private void Hook_ItemDrop_onActivate(Hook_ItemDrop.orig_onActivate orig, ItemDrop self, Hero by, bool lp)
    {
        if (!this.pending.ContainsKey(self.HashlinkPointer) && !this.TryGetRegisteredDrop(self, out _))
        {
            orig(self, by, lp);
        }
    }

    private void Hook_Entity_destroy(Hook_Entity.orig_destroy orig, Entity self)
    {
        orig(self);
        if (self is ItemDrop { destroyed: true } drop)
        {
            this.ForgetDrop(drop);
        }
    }

    private void Hook_Entity_dispose(Hook_Entity.orig_dispose orig, Entity self)
    {
        if (self is ItemDrop drop)
        {
            this.ForgetDrop(drop);
        }
        orig(self);
    }

    private void ForgetDrop(ItemDrop drop)
    {
        this.pending.Remove(drop.HashlinkPointer);
        if (this.TryGetRegisteredDrop(drop, out var netId) && !this.claimed.Contains(netId))
        {
            this.entities.Remove(drop, EntityDespawnReason.Removed);
        }
    }

    private bool TryGetRegisteredDrop(ItemDrop drop, out uint netId)
        => this.entities.TryGetNetId(drop, out netId)
            && this.entities.TryGet(netId, out var entry) && entry.Kind == this.Kind;

    protected override void OnDispose()
    {
        this.hooks.Dispose();
        this.pending.Clear();
        this.claimed.Clear();
        this.awards.Clear();
        foreach (var entry in this.entities.Entries.Where(entry => entry.Kind == this.Kind).ToArray())
        {
            if (entry.Native is ItemDrop { destroyed: false } drop)
            {
                drop.destroy();
            }
        }
    }

    private readonly struct PickupClaim(HashSet<uint> claimed, uint netId) : IDisposable
    {
        public void Dispose() => claimed.Remove(netId);
    }
}
