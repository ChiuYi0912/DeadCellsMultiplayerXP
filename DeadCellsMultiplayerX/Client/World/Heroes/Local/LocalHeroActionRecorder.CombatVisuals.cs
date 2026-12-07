namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

using System.Runtime.CompilerServices;
using dc;
using dc.en;
using dc.en.active;
using dc.hl.types;
using dc.libs.heaps.slib;
using DeadCellsMultiplayerX.Client.World.Entities;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Animation;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;

internal sealed partial class LocalHeroActionRecorder
{
    private readonly HashSet<Entity> combatVisuals = [];
    private readonly ConditionalWeakTable<HSprite, CombatSpriteId> combatSpriteIds = [];
    private readonly Dictionary<SpriteLib, String> combatAtlases = [];
    private uint lastCombatVisualId;

    private sealed record CombatSpriteId(uint Value);

    private void RegisterCombatVisualHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_Boomerang.postUpdate += this.Hook_Boomerang_postUpdate,
            () => Hook_Boomerang.postUpdate -= this.Hook_Boomerang_postUpdate
        );
        group.Subscribe(
            () => Hook_Boomerang.dispose += this.Hook_Boomerang_dispose,
            () => Hook_Boomerang.dispose -= this.Hook_Boomerang_dispose
        );
        group.Subscribe(
            () => Hook_ThrowingAxeEntity.postUpdate += this.Hook_ThrowingAxeEntity_postUpdate,
            () => Hook_ThrowingAxeEntity.postUpdate -= this.Hook_ThrowingAxeEntity_postUpdate
        );
        group.Subscribe(
            () => Hook_CrossEntity.postUpdate += this.Hook_CrossEntity_postUpdate,
            () => Hook_CrossEntity.postUpdate -= this.Hook_CrossEntity_postUpdate
        );
        group.Subscribe(
            () => Hook_CrossEntity.onDie += this.Hook_CrossEntity_onDie,
            () => Hook_CrossEntity.onDie -= this.Hook_CrossEntity_onDie
        );
        group.Subscribe(
            () => Hook_DiverseDeckLightningBall.postUpdate += this.Hook_DiverseDeckLightningBall_postUpdate,
            () => Hook_DiverseDeckLightningBall.postUpdate -= this.Hook_DiverseDeckLightningBall_postUpdate
        );
        group.Subscribe(
            () => Hook_AnathemaProjectile.postUpdate += this.Hook_AnathemaProjectile_postUpdate,
            () => Hook_AnathemaProjectile.postUpdate -= this.Hook_AnathemaProjectile_postUpdate
        );
        group.Subscribe(
            () => Hook_Rod.onTouchGround += this.Hook_Rod_onTouchGround,
            () => Hook_Rod.onTouchGround -= this.Hook_Rod_onTouchGround
        );
        group.Subscribe(
            () => Hook_Rod.initGfx += this.Hook_Rod_initGfx,
            () => Hook_Rod.initGfx -= this.Hook_Rod_initGfx
        );
        group.Subscribe(
            () => Hook_TombstoneEntity.onDie += this.Hook_TombstoneEntity_onDie,
            () => Hook_TombstoneEntity.onDie -= this.Hook_TombstoneEntity_onDie
        );
        group.Subscribe(
            () => Hook_CaltropBase.fixedUpdate += this.Hook_CaltropBase_fixedUpdate,
            () => Hook_CaltropBase.fixedUpdate -= this.Hook_CaltropBase_fixedUpdate
        );
    }

    private static bool IsWeaponVisualEntity(Entity entity) => entity is Bullet or Grenade or AnathemaProjectile or Active
        or Boomerang or ThrowingAxeEntity or CrossEntity or DiverseDeckLightningBall or Rod or TombstoneEntity or Caltrop;

    private void TrackCombatVisual(Entity entity)
    {
        if (this.combatVisuals.Count < HeroCombatVisualSample.MaxPerHero)
        {
            this.combatVisuals.Add(entity);
        }
    }

    internal List<HeroCombatVisualSample>? CaptureCombatVisuals(Hero hero, LevelKey level,
        NativeAnimationCapture animations, long nowMs)
    {
        if (this.combatVisuals.Count == 0 || !this.CanRecord(hero))
        {
            return null;
        }

        List<HeroCombatVisualSample>? samples = null;
        var seen = new HashSet<uint>();
        foreach (var entity in this.combatVisuals.ToArray())
        {
            if (entity.destroyed || !ReferenceEquals(entity._level, hero._level))
            {
                this.combatVisuals.Remove(entity);
                continue;
            }

            CaptureSprite(entity.spr, entity.curLayer);
            switch (entity)
            {
                case StandardTurret turret:
                    CaptureSprite(turret.bow, Const.Class.DP_ROOM_MAIN);
                    CaptureSprites(turret.saws, Const.Class.DP_ROOM_MAIN);
                    break;
                case HeavyTurret turret:
                    CaptureSprite(turret.bow0, Const.Class.DP_ROOM_MAIN);
                    CaptureSprite(turret.bow1, Const.Class.DP_ROOM_MAIN);
                    break;
                case HorizontalTurret turret:
                    CaptureSprite(turret.bow0, Const.Class.DP_ROOM_MAIN);
                    CaptureSprite(turret.bow1, Const.Class.DP_ROOM_MAIN);
                    break;
                case Cannon cannon:
                    CaptureSprite(cannon.leftCannon, Const.Class.DP_ROOM_MAIN_BACK);
                    CaptureSprite(cannon.rightCannon, Const.Class.DP_ROOM_MAIN_BACK);
                    break;
                case GroundSaw trap:
                    CaptureSprites(trap.sawSprites, Const.Class.DP_ROOM_MAIN);
                    break;
                case CrossEntity cross:
                    CaptureSprites(cross.fakeCrosses, Const.Class.DP_ROOM_BACK_FX);
                    break;
            }
        }
        return samples;

        void CaptureSprites(ArrayObj? sprites, int layer)
        {
            if (sprites == null)
            {
                return;
            }
            for (var i = 0; i < sprites.length && samples?.Count != HeroCombatVisualSample.MaxPerHero; i++)
            {
                CaptureSprite(sprites.getDyn(i) as HSprite, layer);
            }
        }

        void CaptureSprite(HSprite? sprite, int layer, uint parentId = 0)
        {
            if (samples?.Count == HeroCombatVisualSample.MaxPerHero || sprite == null
                || sprite.destroyed || sprite.lib == null || sprite.parent == null)
            {
                return;
            }
            var atlas = this.FindCombatAtlas(sprite.lib);
            var group = sprite.groupName?.ToString();
            var frame = sprite.frame;
            if (atlas == null || group == null || !HeroCombatVisualSample.IsValidSprite(atlas, group, frame, layer))
            {
                return;
            }

            var (pivotMode, pivotX, pivotY) = CapturePivot(sprite.pivot);
            var color = sprite.color;
            var state = new HeroCombatVisualState(sprite.x, sprite.y, sprite.rotation, sprite.scaleX, sprite.scaleY,
                sprite.alpha, sprite.visible, pivotMode, pivotX, pivotY, CaptureBlend(sprite.blendMode),
                color == null ? 0xFFFFFF : PackColor(color.x, color.y, color.z));
            if (state.IsValid())
            {
                var id = this.combatSpriteIds.GetValue(sprite, _ => new CombatSpriteId(++this.lastCombatVisualId)).Value;
                if (!seen.Add(id))
                {
                    return;
                }
                (samples ??= []).Add(new(id, atlas, group, frame, layer, state,
                    animations.Capture(sprite, level, nowMs), parentId));

                var children = sprite.children;
                if (children != null)
                {
                    for (var i = 0; i < children.length && samples.Count < HeroCombatVisualSample.MaxPerHero; i++)
                    {
                        CaptureSprite(children.getDyn(i) as HSprite, layer, id);
                    }
                }
            }
        }
    }

    private string? FindCombatAtlas(SpriteLib library)
    {
        var assets = Assets.Class;
        var builtIn = library switch
        {
            _ when library == assets.gameElements => ClientHeroCombatVisuals.GameElementsAtlas,
            _ when library == assets.fx => ClientHeroCombatVisuals.CommonFxAtlas,
            _ when library == assets.fxWeapon => ClientHeroCombatVisuals.WeaponFxAtlas,
            _ when library == assets.fxEnemy => ClientHeroCombatVisuals.EnemyFxAtlas,
            _ when library == assets.fxDisplace => ClientHeroCombatVisuals.DisplaceFxAtlas,
            _ => null,
        };
        if (builtIn != null)
        {
            return builtIn;
        }

        if (this.combatAtlases.TryGetValue(library, out var cached) && ClientHeroCombatVisuals.FindCachedAtlas(cached) == library)
        {
            return cached.ToString();
        }

        var keys = assets.lib.cache.keys();
        while (keys.hasNext.Invoke())
        {
            var key = keys.next.Invoke();
            if (ClientHeroCombatVisuals.FindCachedAtlas(key) == library)
            {
                this.combatAtlases[library] = key;
                return key.ToString();
            }
        }
        return null;
    }

    private void Hook_Boomerang_postUpdate(Hook_Boomerang.orig_postUpdate orig, Boomerang self)
        => this.RunWithCombatVisualOwner(self, self.parent as Hero, () => orig(self));

    private void Hook_Boomerang_dispose(Hook_Boomerang.orig_dispose orig, Boomerang self)
        => this.RunWithCombatVisualOwner(self, self.parent as Hero, () => orig(self));

    private void Hook_ThrowingAxeEntity_postUpdate(Hook_ThrowingAxeEntity.orig_postUpdate orig, ThrowingAxeEntity self)
        => this.RunWithCombatVisualOwner(self, self.attackData?.source as Hero, () => orig(self));

    private void Hook_CrossEntity_postUpdate(Hook_CrossEntity.orig_postUpdate orig, CrossEntity self)
        => this.RunWithCombatVisualOwner(self, self.parent as Hero, () => orig(self));

    private void Hook_CrossEntity_onDie(Hook_CrossEntity.orig_onDie orig, CrossEntity self)
        => this.RunWithCombatVisualOwner(self, self.parent as Hero, () => orig(self));

    private void Hook_DiverseDeckLightningBall_postUpdate(Hook_DiverseDeckLightningBall.orig_postUpdate orig,
        DiverseDeckLightningBall self)
        => this.RunWithCombatVisualOwner(self, self.power?.owner as Hero, () => orig(self));

    private void Hook_AnathemaProjectile_postUpdate(Hook_AnathemaProjectile.orig_postUpdate orig, AnathemaProjectile self)
        => this.RunWithCombatVisualOwner(self, self.attackData?.source as Hero, () => orig(self));

    private void Hook_Rod_onTouchGround(Hook_Rod.orig_onTouchGround orig, Rod self)
        => this.RunWithCombatVisualOwner(self, self.power?.owner as Hero, () => orig(self));

    private void Hook_Rod_initGfx(Hook_Rod.orig_initGfx orig, Rod self)
        => this.RunWithCombatVisualOwner(self, self.power?.owner as Hero, () => orig(self));

    private void Hook_TombstoneEntity_onDie(Hook_TombstoneEntity.orig_onDie orig, TombstoneEntity self)
        => this.RunWithCombatVisualOwner(self, null, () => orig(self));

    private void Hook_CaltropBase_fixedUpdate(Hook_CaltropBase.orig_fixedUpdate orig, CaltropBase self)
        => this.RunWithCombatVisualOwner(self, self is Caltrop ? self.hero : null, () => orig(self));

    private void RunWithCombatVisualOwner(Entity entity, Hero? nativeOwner, Action execute)
    {
        var owner = this.FindParticleEmitterOwner(entity);
        if (owner == null && nativeOwner != null && this.CanRecord(nativeOwner) && !entity.destroyed)
        {
            owner = nativeOwner;
            this.TrackWeaponEffectEmitter(entity, owner);
        }

        if (owner == null)
        {
            execute();
            return;
        }
        this.WithWeaponEffectOwner(owner, execute, this.FindEmitterKillAction(entity));
    }
}
