namespace DeadCellsMultiplayerX.Server.World.Heroes.Replication;

using dc;
using dc.en;
using dc.libs.heaps.slib;
using dc.tool.skill;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Animation;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using MessagePack;

/// <summary>Replicates the sprites of actual server projectiles and deployables.</summary>
internal sealed class ServerHeroCombatVisuals(
    ServerEntityRegistry entities, ServerHeroManager heroes, Func<SpriteLib, string?> atlasOf, Func<long> clock)
    : IServerEntityKindHandler, IDisposable
{
    private readonly NativeAnimationCapture animation = new(clock);
    private readonly HookGroup hooks = new();
    private ServerHero? owner;

    public EntityKind Kind => EntityKind.HeroCombatVisual;

    public void RegisterHooks()
    {
        this.animation.RegisterHooks(this.hooks);
        this.hooks.Subscribe(() => Hook_Entity.init += this.Hook_Entity_init,
            () => Hook_Entity.init -= this.Hook_Entity_init);
        this.hooks.Subscribe(() => Hook_Entity.dispose += this.Hook_Entity_dispose,
            () => Hook_Entity.dispose -= this.Hook_Entity_dispose);
        this.hooks.Subscribe(() => Hook_OldSkill.execute += this.Hook_OldSkill_execute,
            () => Hook_OldSkill.execute -= this.Hook_OldSkill_execute);
        this.hooks.Subscribe(() => Hook_Bullet.postUpdate += this.Hook_Bullet_postUpdate,
            () => Hook_Bullet.postUpdate -= this.Hook_Bullet_postUpdate);
    }

    public T Capture<T>(ServerHero actor, Func<T> execute)
    {
        var previous = this.owner;
        this.owner = actor;
        try
        {
            return execute();
        }
        finally
        {
            this.owner = previous;
        }
    }

    public bool IsAlive(ServerEntityEntry entry) => entry.Native is Entity entity && !entity.destroyed;

    public bool TryPrepareSpawn(ServerEntityEntry entry)
    {
        if (entry.Native is not Entity entity || entity.spr == null || entity._level == null
            || entity.spr.lib == null || atlasOf(entity.spr.lib) is not string atlas
            || entity.spr.groupName == null)
        {
            return false;
        }

        ServerEntityRegistry.UpdateLevel(entry, entity._level);
        entry.Spawn.EntityData = MessagePackSerializer.Serialize(new HeroCombatVisualSpawn
        {
            OwnerGuid = (string)entry.Descriptor!,
            Atlas = atlas,
            Group = entity.spr.groupName.ToString(),
            Frame = entity.spr.frame,
            Layer = entity.curLayer,
        });
        entry.SpawnSerialized = true;
        return true;
    }

    public EntityDynamic? BuildDynamic(ServerEntityEntry entry, long serverTimeMs)
    {
        if (entry.Native is not Entity entity || entity.spr == null)
        {
            return null;
        }

        var sprite = entity.spr;
        var level = new LevelKey(entry.Spawn.LevelId, entry.Spawn.SubLevelIndex);
        return new EntityDynamic
        {
            NetId = entry.NetId,
            Kind = this.Kind,
            LevelId = level.LevelId,
            SubLevelIndex = level.SubLevelIndex,
            Pos = new PosVector(entity.cx, entity.cy, entity.xr, entity.yr, entity.dir, entity.dx, entity.dy, entity.bdx, entity.bdy),
            Animation = this.animation.Capture(sprite, level, serverTimeMs),
            CombatVisual = new HeroCombatVisualState(sprite.x, sprite.y, sprite.rotation, sprite.scaleX,
                sprite.scaleY, sprite.alpha, sprite.visible),
        };
    }

    public void Dispose()
    {
        this.hooks.Dispose();
        this.animation.Clear();
    }

    private void Hook_Entity_init(Hook_Entity.orig_init orig, Entity self)
    {
        orig(self);
        if (this.owner != null && (self is Active or Bullet or Grenade) && !self.destroyed && self._level != null)
        {
            this.Track(self, this.owner);
        }
    }

    private void Hook_Entity_dispose(Hook_Entity.orig_dispose orig, Entity self)
    {
        if ((self is Active or Bullet or Grenade) && entities.TryGetNetId(self, out var id)
            && entities.TryGet(id, out var entry) && entry.Kind == this.Kind)
        {
            entities.Remove(self, EntityDespawnReason.Removed);
        }
        orig(self);
    }

    private void Hook_Bullet_postUpdate(Hook_Bullet.orig_postUpdate orig, Bullet self)
    {
        orig(self);
        if (!self.destroyed && self.spr != null && self._level != null && !entities.TryGetNetId(self, out _)
            && self.atk?.source is Hero hero && heroes.TryGet(hero, out var actor))
        {
            this.Track(self, actor);
        }
    }

    private void Hook_OldSkill_execute(Hook_OldSkill.orig_execute orig, OldSkill self, double? ratio)
    {
        if (self.owner is not Hero hero || !heroes.TryGet(hero, out var actor))
        {
            orig(self, ratio);
            return;
        }

        var previous = this.owner;
        this.owner = actor;
        try
        {
            orig(self, ratio);
        }
        finally
        {
            this.owner = previous;
        }
    }

    private void Track(Entity entity, ServerHero actor)
        => entities.Register(this.Kind, entity, actor.OwnerGuid, entity._level);
}
