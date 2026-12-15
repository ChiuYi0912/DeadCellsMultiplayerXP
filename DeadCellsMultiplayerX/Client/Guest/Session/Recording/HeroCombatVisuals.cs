namespace DeadCellsMultiplayerX.Client.Guest.Session.Recording;

using System.Runtime.CompilerServices;
using dc.en.active;
using dc.en;
using dc.hl.types;
using dc.libs.heaps.slib;
using dc;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Entities;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Animation;

internal sealed class HeroCombatVisuals : IOnHeroGenerationChanged, IOnHeroEmitterTracked, IDisposable
{
    private readonly LocalHeroRecorder actions;
    private readonly HeroAttackOrigins origins;
    private readonly HookGroup hooks = new();
    private readonly HashSet<Entity> combatVisuals = [];
    private readonly ConditionalWeakTable<HSprite, CombatSpriteId> combatSpriteIds = [];
    private readonly Dictionary<SpriteLib, String> combatAtlases = [];
    private uint lastCombatVisualId;

    private sealed record CombatSpriteId(uint Value);

    internal HeroCombatVisuals(LocalHeroRecorder actions, HeroAttackOrigins origins)
    {
        this.actions = actions;
        this.origins = origins;

        this.hooks.Listen(this);
        this.hooks.Subscribe(() => Hook_Bullet.fixedUpdate += this.Hook_Bullet_fixedUpdate,
            () => Hook_Bullet.fixedUpdate -= this.Hook_Bullet_fixedUpdate);
        this.hooks.Subscribe(() => Hook_Bullet.postUpdate += this.Hook_Bullet_postUpdate,
            () => Hook_Bullet.postUpdate -= this.Hook_Bullet_postUpdate);
        this.hooks.Subscribe(() => Hook_Grenade.fixedUpdate += this.Hook_Grenade_fixedUpdate,
            () => Hook_Grenade.fixedUpdate -= this.Hook_Grenade_fixedUpdate);
        this.hooks.Subscribe(() => Hook_Grenade.postUpdate += this.Hook_Grenade_postUpdate,
            () => Hook_Grenade.postUpdate -= this.Hook_Grenade_postUpdate);
        this.hooks.Subscribe(() => Hook_Active.fixedUpdate += this.Hook_Active_fixedUpdate,
            () => Hook_Active.fixedUpdate -= this.Hook_Active_fixedUpdate);
        this.hooks.Subscribe(() => Hook_Power.update += this.Hook_Power_update,
            () => Hook_Power.update -= this.Hook_Power_update);
        this.hooks.Subscribe(
            () => Hook_Boomerang.postUpdate += this.Hook_Boomerang_postUpdate,
            () => Hook_Boomerang.postUpdate -= this.Hook_Boomerang_postUpdate
        );
        this.hooks.Subscribe(
            () => Hook_Boomerang.dispose += this.Hook_Boomerang_dispose,
            () => Hook_Boomerang.dispose -= this.Hook_Boomerang_dispose
        );
        this.hooks.Subscribe(
            () => Hook_ThrowingAxeEntity.postUpdate += this.Hook_ThrowingAxeEntity_postUpdate,
            () => Hook_ThrowingAxeEntity.postUpdate -= this.Hook_ThrowingAxeEntity_postUpdate
        );
        this.hooks.Subscribe(
            () => Hook_CrossEntity.postUpdate += this.Hook_CrossEntity_postUpdate,
            () => Hook_CrossEntity.postUpdate -= this.Hook_CrossEntity_postUpdate
        );
        this.hooks.Subscribe(
            () => Hook_CrossEntity.onDie += this.Hook_CrossEntity_onDie,
            () => Hook_CrossEntity.onDie -= this.Hook_CrossEntity_onDie
        );
        this.hooks.Subscribe(
            () => Hook_DiverseDeckLightningBall.postUpdate += this.Hook_DiverseDeckLightningBall_postUpdate,
            () => Hook_DiverseDeckLightningBall.postUpdate -= this.Hook_DiverseDeckLightningBall_postUpdate
        );
        this.hooks.Subscribe(
            () => Hook_AnathemaProjectile.postUpdate += this.Hook_AnathemaProjectile_postUpdate,
            () => Hook_AnathemaProjectile.postUpdate -= this.Hook_AnathemaProjectile_postUpdate
        );
        this.hooks.Subscribe(
            () => Hook_Rod.onTouchGround += this.Hook_Rod_onTouchGround,
            () => Hook_Rod.onTouchGround -= this.Hook_Rod_onTouchGround
        );
        this.hooks.Subscribe(
            () => Hook_Rod.initGfx += this.Hook_Rod_initGfx,
            () => Hook_Rod.initGfx -= this.Hook_Rod_initGfx
        );
        this.hooks.Subscribe(
            () => Hook_TombstoneEntity.onDie += this.Hook_TombstoneEntity_onDie,
            () => Hook_TombstoneEntity.onDie -= this.Hook_TombstoneEntity_onDie
        );
        this.hooks.Subscribe(
            () => Hook_CaltropBase.fixedUpdate += this.Hook_CaltropBase_fixedUpdate,
            () => Hook_CaltropBase.fixedUpdate -= this.Hook_CaltropBase_fixedUpdate
        );
    }

    void IOnHeroEmitterTracked.OnHeroEmitterTracked(IOnHeroEmitterTracked.Emitter emitter)
    {
        var sourceMatchesOrigins = emitter.Source == this.origins;
        if (sourceMatchesOrigins)
        {
            this.TrackCombatVisual(emitter.Entity);
        }
    }

    void IOnHeroGenerationChanged.OnHeroGenerationChanged(IOnHeroGenerationChanged.Change change)
    {
        var sourceDiffersFromActions = change.Source != this.actions;
        if (sourceDiffersFromActions)
        {
            return;
        }
        this.combatVisuals.Clear();
        if (change.EpochChanged)
        {
            this.combatAtlases.Clear();
        }
    }

    private void TrackCombatVisual(Entity entity)
    {
        var combatVisualsCountBelowMaxPerHero = this.combatVisuals.Count < HeroCombatVisualSample.MaxPerHero;
        if (combatVisualsCountBelowMaxPerHero)
        {
            this.combatVisuals.Add(entity);
        }
    }

    internal List<HeroCombatVisualSample>? CaptureCombatVisuals(Hero hero, LevelKey level,
        AnimationRecorder animations, long nowMs)
    {
        var combatVisualsIsEmptyOrCannotRecord = this.combatVisuals.Count == 0 || !this.actions.CanRecord(hero);
        if (combatVisualsIsEmptyOrCannotRecord)
        {
            return null;
        }

        List<HeroCombatVisualSample>? samples = null;
        var seen = new HashSet<uint>();
        foreach (var entity in this.combatVisuals.ToArray())
        {
            var shouldRemove = entity.destroyed || !ReferenceEquals(entity._level, hero._level);
            if (shouldRemove)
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
            var samplesCountMatchesMaxPerHero = samples?.Count == HeroCombatVisualSample.MaxPerHero;
            if (samplesCountMatchesMaxPerHero || sprite == null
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

            var (pivotMode, pivotX, pivotY) = HeroSpriteEffects.CapturePivot(sprite.pivot);
            var color = sprite.color;
            var state = new HeroCombatVisualState(sprite.x, sprite.y, sprite.rotation, sprite.scaleX, sprite.scaleY,
                sprite.alpha, sprite.visible, pivotMode, pivotX, pivotY, HeroSpriteEffects.CaptureBlend(sprite.blendMode),
                color == null ? 0xFFFFFF : HeroSpriteEffects.PackColor(color.x, color.y, color.z));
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
        var hasBuiltIn = builtIn != null;
        if (hasBuiltIn)
        {
            return builtIn;
        }

        if (this.combatAtlases.TryGetValue(library, out var cached))
        {
            var findCachedAtlasMatchesLibrary = ClientHeroCombatVisuals.FindCachedAtlas(cached) == library;
            if (findCachedAtlasMatchesLibrary)
            {
                return cached.ToString();
            }
        }

        var keys = assets.lib.cache.keys();
        while (keys.hasNext.Invoke())
        {
            var key = keys.next.Invoke();
            var findCachedAtlasMatchesLibraryNow = ClientHeroCombatVisuals.FindCachedAtlas(key) == library;
            if (findCachedAtlasMatchesLibraryNow)
            {
                this.combatAtlases[library] = key;
                return key.ToString();
            }
        }
        return null;
    }

    private void Hook_Bullet_fixedUpdate(Hook_Bullet.orig_fixedUpdate orig, Bullet self)
    {
        var owner = this.origins.BulletOwner(self);
        var hasOwner = owner != null;
        if (hasOwner)
        {
            this.origins.RunAs(owner, () => orig(self), this.origins.FromEmitter(self));
            return;
        }
        orig(self);
    }

    private void Hook_Bullet_postUpdate(Hook_Bullet.orig_postUpdate orig, Bullet self)
    {
        var owner = this.origins.BulletOwner(self);
        var hasOwnerNow = owner != null;
        if (hasOwnerNow)
        {
            if (!self.destroyed)
            {
                this.TrackCombatVisual(self);
            }
            this.origins.RunAs(owner, () => orig(self), this.origins.FromEmitter(self));
            return;
        }
        orig(self);
    }

    private void Hook_Grenade_fixedUpdate(Hook_Grenade.orig_fixedUpdate orig, Grenade self)
    {
        var owner = this.origins.EmitterOwner(self);
        var hasEffectOwner = owner != null;
        if (hasEffectOwner)
        {
            this.origins.RunAs(owner, () => orig(self), this.origins.FromEmitter(self));
            return;
        }
        orig(self);
    }

    private void Hook_Grenade_postUpdate(Hook_Grenade.orig_postUpdate orig, Grenade self)
    {
        var owner = this.origins.EmitterOwner(self);
        var hasPowerOwner = owner != null;
        if (hasPowerOwner)
        {
            this.origins.RunAs(owner, () => orig(self), this.origins.FromEmitter(self));
            return;
        }
        orig(self);
    }

    private void Hook_Active_fixedUpdate(Hook_Active.orig_fixedUpdate orig, Active self)
    {
        var owner = this.origins.EmitterOwner(self);
        var hasOwner3 = owner != null;
        if (hasOwner3)
        {
            this.origins.RunAs(owner, () => orig(self), this.origins.FromEmitter(self));
            return;
        }
        orig(self);
    }

    private void Hook_Power_update(Hook_Power.orig_update orig, Power self)
    {
        var owner = self?.owner as Hero;
        var hasOwnerAndCanRecord = owner != null && this.actions.CanRecord(owner);
        if (hasOwnerAndCanRecord)
        {
            this.origins.RunAs(owner, () => orig(self));
            return;
        }
        orig(self);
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
        var owner = this.origins.EmitterOwner(entity);
        var ownerIsMissing = owner == null;
        if (ownerIsMissing && nativeOwner != null && this.actions.CanRecord(nativeOwner) && !entity.destroyed)
        {
            owner = nativeOwner;
            this.origins.TrackEmitter(entity, owner);
        }

        var ownerIsMissingNow = owner == null;
        if (ownerIsMissingNow)
        {
            execute();
            return;
        }
        this.origins.RunAs(owner, execute, this.origins.FromEmitter(entity));
    }

    public void Dispose() => this.hooks.Dispose();
}
