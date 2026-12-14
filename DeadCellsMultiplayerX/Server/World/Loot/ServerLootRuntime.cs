namespace DeadCellsMultiplayerX.Server.World.Loot;

using dc;
using dc.en.inter;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Gameplay.Heroes;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Gameplay.Loot;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using DeadCellsMultiplayerX.Server.World.Doors;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using NativeGoldNugget = dc.en.inter.GoldNugget;
using NativePickup = dc.en.Loot;

internal sealed class ServerLootRuntime : ScopedEventReceiver, IOnMobDying, IOnExtendedMobDropCapture
{
    private readonly ServerEntityRegistry entities;
    internal LootPickup Pickup { get; }
    private readonly HookGroup hooks = new();
    private readonly DropCapture<Entity> capture = new(static entity => entity is NativePickup or ItemDrop);
    private List<GoldNuggetPosition> brokenGoldNuggets = [];

    public ServerLootRuntime(ServerEntityRegistry entities, ServerDoorKeys doorKeys)
    {
        this.entities = entities;
        this.Pickup = new LootPickup(entities, doorKeys);
        this.hooks.Subscribe(
            () => Hook_Level.updatedDelayedLoots += this.Hook_Level_updatedDelayedLoots,
            () => Hook_Level.updatedDelayedLoots -= this.Hook_Level_updatedDelayedLoots
        );
        this.capture.RegisterHooks(this.hooks);
        this.hooks.Subscribe(
            () => Hook_GoldNugget.onDie += this.Hook_GoldNugget_onDie,
            () => Hook_GoldNugget.onDie -= this.Hook_GoldNugget_onDie
        );
        this.Pickup.RegisterHooks(this.hooks);
    }

    // Custom drops share the same native creation and entity replication as vanilla drops.
    public uint Spawn(Level level, LootSpawnData data)
    {
        var entity = LootSpawns.Create(level, data);
        if (entity == null)
        {
            return 0;
        }
        var spawn = LootRules.IsResource(entity) ? LootSpawns.Describe(entity) ?? data : data;
        this.Pickup.Register(entity, spawn);
        entity.onDropAsLoot();
        return this.entities.TryGetNetId(entity, out var netId) ? netId : 0;
    }

    public List<GoldNuggetPosition> CollectBrokenGoldNuggets() => this.brokenGoldNuggets;

    public HeroRejection BreakGoldNugget(ServerHero actor, Level level, GoldNuggetRequestData request)
    {
        var key = GameLevels.KeyOf(level);
        var position = new GoldNuggetPosition(key.LevelId, key.SubLevelIndex, request.Cx, request.Cy);
        if (this.brokenGoldNuggets.Contains(position))
        {
            return HeroRejection.None;
        }
        var hero = actor.Hero;
        var cannotBreakGoldNugget = System.Math.Abs((long)hero.cx - request.Cx) > 2 || System.Math.Abs((long)hero.cy - request.Cy) > 2;
        if (cannotBreakGoldNugget)
        {
            return HeroRejection.InvalidRequest;
        }
        var nugget = LootRules.FindGoldNugget(level, request.Cx, request.Cy);
        if (nugget == null || !LootRules.IsInPickupRange(nugget, hero))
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
        if (LootRules.IsResource(entity))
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

        var data = LootSpawns.Describe(entity);
        if (data is not null)
        {
            this.Pickup.Register(entity, data);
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

    private void Hook_GoldNugget_onDie(Hook_GoldNugget.orig_onDie orig, NativeGoldNugget self)
    {
        var level = self._level;
        var key = GameLevels.KeyOf(level);
        var position = new GoldNuggetPosition(key.LevelId, key.SubLevelIndex, self.cx, self.cy);
        var hasLevelAndNotContainsPosition = level != null && !this.brokenGoldNuggets.Contains(position);
        if (hasLevelAndNotContainsPosition)
        {
            this.brokenGoldNuggets = [.. this.brokenGoldNuggets, position];
            this.capture.Run(level, () => orig(self), this.TrackNativeResource);
        }
    }

    protected override void OnDispose()
    {
        this.hooks.Dispose();
        this.Pickup.Dispose();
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
