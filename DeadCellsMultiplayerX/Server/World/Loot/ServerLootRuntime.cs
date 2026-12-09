namespace DeadCellsMultiplayerX.Server.World.Loot;

using dc;
using dc.en;
using dc.en.inter;
using dc.en.loot;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Engine.Adapters.Entities;
using DeadCellsMultiplayerX.Engine.Adapters.Loot;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Death;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Engine.Utilities;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Server.World.Doors;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Replication;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using NativeGoldNugget = dc.en.inter.GoldNugget;
using NativePickup = dc.en.Loot;

internal sealed partial class ServerLootRuntime : ScopedEventReceiver, IOnMobDying, IOnExtendedMobDropCapture
{
    private readonly ServerEntityRegistry entities;
    private readonly ServerDoorKeys doorKeys;
    private readonly HookGroup hooks = new();
    private readonly NativeDropCapture<Entity> capture = new(static entity => entity is NativePickup or ItemDrop);
    private readonly HashSet<uint> claiming = [];
    private readonly PickupAwardLedger<LootPickedUpData> awards = new();
    private List<GoldNuggetPosition> brokenGoldNuggets = [];

    public ServerLootRuntime(ServerEntityRegistry entities, ServerDoorKeys doorKeys)
    {
        this.entities = entities;
        this.doorKeys = doorKeys;
        this.hooks.Subscribe(
            () => Hook_Level.updatedDelayedLoots += this.Hook_Level_updatedDelayedLoots,
            () => Hook_Level.updatedDelayedLoots -= this.Hook_Level_updatedDelayedLoots
        );
        this.capture.RegisterHooks(this.hooks);
        this.hooks.Subscribe(
            () => Hook_Entity.destroy += this.Hook_Entity_destroy,
            () => Hook_Entity.destroy -= this.Hook_Entity_destroy
        );
        this.hooks.Subscribe(
            () => Hook_GoldNugget.onDie += this.Hook_GoldNugget_onDie,
            () => Hook_GoldNugget.onDie -= this.Hook_GoldNugget_onDie
        );
        this.RegisterMagnetHooks();
    }

    // Custom drops share the same native creation and entity replication as vanilla drops.
    public uint Spawn(Level level, LootSpawnData data)
    {
        var entity = NativeLoot.Create(level, data);
        if (entity == null)
        {
            return 0;
        }
        var spawn = NativeLoot.IsResource(entity) ? NativeLoot.Describe(entity) ?? data : data;
        this.Register(entity, spawn);
        entity.onDropAsLoot();
        return this.entities.TryGetNetId(entity, out var netId) ? netId : 0;
    }

    private HeroRejection CommitPickup(ServerHero actor, NativePickup loot, LootSpawnData data, uint netId, Level level)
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
        this.CollectNativeReward(game, hero, loot, data, reward);

        if (this.IsDisposed)
        {
            return HeroRejection.NotReady;
        }
        if (reward.KeyId != null && reward.KeyDelta > 0)
        {
            this.doorKeys.Grant(actor.OwnerGuid, reward.KeyId, reward.KeyDelta);
        }
        this.awards.Record(actor.OwnerGuid, reward);
        this.UnregisterLoot(loot, netId, EntityDespawnReason.PickedUp);
        if (!loot.destroyed)
        {
            loot.destroy();
        }
        return HeroRejection.None;
    }

    private void CollectNativeReward(Game game, Hero hero, NativePickup loot, LootSpawnData data, LootPickedUpData reward)
    {
        var beforeGold = game.data.money;
        var beforeCells = hero.cells;
        var key = NativeLoot.IsDoorKey(loot) && loot is PreciousItem precious ? precious.item.getItemKind() : null;
        var beforeKeys = key == null ? 0 : hero.inventory.countItemKind(key);
        if (loot is GenericCell)
        {
            loot.magnetedTo = hero;
        }

        this.committingNativePickup = (loot, hero);
        loot.pickUp(hero);

        reward.Gold = game.data.money - beforeGold;
        reward.Cells = hero.cells - beforeCells;
        reward.ComboGold = data.Combo ? data.Amount : 0;
        if (key != null)
        {
            reward.KeyId = key.ToString();
            reward.KeyDelta = hero.inventory.countItemKind(key) - beforeKeys;
        }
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

    public List<PickupAward<LootPickedUpData>> CollectPendingAwards() => this.awards.Collect();

    public void RegisterDoorKey(PreciousItem item)
    {
        if (!this.entities.TryGetNetId(item, out _) && NativeLoot.IsDoorKey(item))
        {
            this.TrackNativeDrop(item);
        }
    }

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
        if (System.Math.Abs((long)hero.cx - request.Cx) > 2 || System.Math.Abs((long)hero.cy - request.Cy) > 2)
        {
            return HeroRejection.InvalidRequest;
        }
        var nugget = NativeLoot.FindGoldNugget(level, request.Cx, request.Cy);
        if (nugget == null || !NativeLoot.IsInPickupRange(nugget, hero))
        {
            return HeroRejection.InvalidRequest;
        }
        using var context = HeroContextScope.Enter(level.game, hero);
        nugget.onActivate(hero, false);
        return this.brokenGoldNuggets.Contains(position)
            ? HeroRejection.None : HeroRejection.ExecutionFailed;
    }

    private void TrackNativeResource(Entity entity)
    {
        if (NativeLoot.IsResource(entity))
        {
            this.TrackNativeDrop(entity);
        }
    }

    private void TrackNativeDrop(Entity entity)
    {
        if (this.IsDisposed)
        {
            return;
        }

        var data = NativeLoot.Describe(entity);
        if (data is not null)
        {
            this.Register(entity, data);
        }
    }

    private void Hook_Level_updatedDelayedLoots(Hook_Level.orig_updatedDelayedLoots orig, Level self)
    {
        if (this.capture.IsCapturing(self))
        {
            orig(self);
            return;
        }

        this.capture.Run(self, () => orig(self), this.TrackNativeResource);
    }

    void IOnMobDying.OnMobDying(MobDeathContext death)
        => this.CaptureMobDrops(death);

    void IOnExtendedMobDropCapture.OnExtendedMobDropCapture(MobDeathContext death)
        => this.CaptureMobDrops(death);

    private void CaptureMobDrops(MobDeathContext death)
    {
        if (this.IsDisposed)
        {
            return;
        }
        if (this.entities.AreMobDropsSuppressed(death.Mob))
        {
            death.DiscardQueuedDrops();
            death.CaptureLootDrops(this.capture, static drop => drop.destroy());
            return;
        }
        death.CaptureLootDrops(this.capture, this.TrackNativeDrop);
    }

    private uint Register(Entity entity, LootSpawnData data, bool maySplit = true)
    {
        if (this.entities.TryGetNetId(entity, out var existing))
        {
            return existing;
        }
        var isResource = NativeLoot.IsResource(entity);
        if (isResource)
        {
            NativeLoot.DisableEntityPickup(entity);
            if (entity is NativePickup loot && (loot.magnetedTo != null || loot.magneting))
            {
                NativeLoot.ResetMagnet(loot, data.CellScale);
            }
        }
        var netId = this.entities.Register(EntityKind.Loot, entity, new ServerLootState(data, maySplit), entity._level);
        if (isResource)
        {
            this.resourceIds.Add(netId);
        }
        return netId;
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
            this.capture.Run(level, () => orig(self), this.TrackNativeResource);
        }
    }

    protected override void OnDispose()
    {
        this.hooks.Dispose();
        this.claiming.Clear();
        this.resourceIds.Clear();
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
