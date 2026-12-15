namespace DeadCellsMultiplayerX.Client.Guest.Session.Recording;

using dc.en;
using dc.hl.types;
using dc.libs.heaps.slib._AnimManager;
using dc.libs.heaps.slib;
using dc.libs.heaps;
using dc.shader;
using dc;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine;
using Hashlink.Virtuals;
using HaxeProxy.Runtime;
using ModCore.Events;
using WeaponSkillInfo = Hashlink.Virtuals.virtual_animId_animSpd_area_breachBonus_canCrit_charge_coolDown_critMul_dynamicCharge_earlyCombo_fxId_fxProps_glowColor_hitFrame_lockCtrlAfter_onionSkinFrame_onionSkinOffX_power_props_sfxCharge_sfxHit_sfxProps_sfxRelease_;

internal sealed class HeroSpriteEffects : IOnHeroAttackEnded, IOnHeroGenerationChanged, IDisposable
{
    private readonly LocalHeroRecorder actions;
    private readonly HeroAttackOrigins origins;
    private readonly HeroParticleEffects particles;
    private readonly HookGroup hooks = new();
    private readonly List<(Fx Fx, HParticle Particle)> pendingTextureAnimations = [];

    internal HeroSpriteEffects(LocalHeroRecorder actions, HeroAttackOrigins origins, HeroParticleEffects particles)
    {
        this.actions = actions;
        this.origins = origins;
        this.particles = particles;

        this.hooks.Listen(this);
        this.hooks.Subscribe(
            () => Hook_Fx.playWeaponAnimFromObject += this.Hook_Fx_playWeaponAnimFromObject,
            () => Hook_Fx.playWeaponAnimFromObject -= this.Hook_Fx_playWeaponAnimFromObject
        );
        this.hooks.Subscribe(
            () => Hook_Fx.playWeaponFx += this.Hook_Fx_playWeaponFx,
            () => Hook_Fx.playWeaponFx -= this.Hook_Fx_playWeaponFx
        );
        this.hooks.Subscribe(
            () => Hook_Fx.playAnim += this.Hook_Fx_playAnim,
            () => Hook_Fx.playAnim -= this.Hook_Fx_playAnim
        );
        this.hooks.Subscribe(
            () => Hook_Fx.playAnimOld += this.Hook_Fx_playAnimOld,
            () => Hook_Fx.playAnimOld -= this.Hook_Fx_playAnimOld
        );
        this.hooks.Subscribe(
            () => Hook_Fx.playParticleAnim += this.Hook_Fx_playParticleAnim,
            () => Hook_Fx.playParticleAnim -= this.Hook_Fx_playParticleAnim
        );
        this.hooks.Subscribe(
            () => Hook_Fx.playEnmAnim += this.Hook_Fx_playEnmAnim,
            () => Hook_Fx.playEnmAnim -= this.Hook_Fx_playEnmAnim
        );
        this.hooks.Subscribe(
            () => Hook_Fx.playEnmAnimTop += this.Hook_Fx_playEnmAnimTop,
            () => Hook_Fx.playEnmAnimTop -= this.Hook_Fx_playEnmAnimTop
        );
    }

    void IOnHeroGenerationChanged.OnHeroGenerationChanged(IOnHeroGenerationChanged.Change change)
    {
        var sourceMatchesActions = change.Source == this.actions;
        if (sourceMatchesActions)
        {
            this.pendingTextureAnimations.Clear();
        }
    }

    void IOnHeroAttackEnded.OnHeroAttackEnded(IOnHeroAttackEnded.Attack attack)
    {
        var hasNoPendingAnimationsForAttack = attack.Source != this.origins || this.pendingTextureAnimations.Count == 0;
        if (hasNoPendingAnimationsForAttack)
        {
            return;
        }

        var effects = this.pendingTextureAnimations.ToArray();
        this.pendingTextureAnimations.Clear();
        foreach (var (fx, particle) in effects)
        {
            this.RecordTextureAnimation(attack.Owner, fx, particle);
        }
    }

    private HSprite Hook_Fx_playWeaponAnimFromObject(Hook_Fx.orig_playWeaponAnimFromObject orig,
        Fx self, dc.h2d.Object parent, WeaponSkillInfo info, double attackSpeed,
        double? x, double? y, String customId, int? innerColor, int? outerColor)
    {
        var sprite = orig(self, parent, info, attackSpeed, x, y, customId, innerColor, outerColor);
        this.RecordWeaponSprite(this.actions.LocalHero, self, sprite);
        return sprite;
    }

    private HSprite Hook_Fx_playWeaponFx(Hook_Fx.orig_playWeaponFx orig, Fx self, Entity entity,
        String id, Ref<double> speed, ArrayBytes_Int offset, int? innerColor, int? outerColor)
    {
        var sprite = orig(self, entity, id, speed, offset, innerColor, outerColor);
        this.RecordWeaponSprite(entity as Hero, self, sprite);
        return sprite;
    }

    private HParticle Hook_Fx_playAnim(Hook_Fx.orig_playAnim orig, Fx self, String id,
        double x, double y, int dir, Ref<double> scaleX, Ref<double> scaleY, Ref<double> speed,
        virtual_icon_id_ allocMode, Ref<double> alpha, Ref<bool> loop, Ref<double> loopDuration)
    {
        var particle = orig(self, id, x, y, dir, scaleX, scaleY, speed, allocMode, alpha, loop, loopDuration);
        this.QueueTextureAnimation(self, particle);
        return particle;
    }

    private HParticle Hook_Fx_playAnimOld(Hook_Fx.orig_playAnimOld orig, Fx self, String id,
        double x, double y, int dir, double? scale, double? speed, bool? add, Ref<bool> loop)
    {
        var particle = orig(self, id, x, y, dir, scale, speed, add, loop);
        var hero = this.origins.Owner;
        if (this.particles.CapturingBlood && hero != null)
        {
            this.particles.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.BloodHit, x, y, Direction: dir));
        }
        else
        {
            this.QueueTextureAnimation(self, particle);
        }
        return particle;
    }

    private HParticle Hook_Fx_playEnmAnim(Hook_Fx.orig_playEnmAnim orig, Fx self, String id,
        double x, double y, int dir, double? scale, double? speed, bool? add, Ref<double> alpha)
    {
        var particle = orig(self, id, x, y, dir, scale, speed, add, alpha);
        this.QueueTextureAnimation(self, particle);
        return particle;
    }

    private HParticle Hook_Fx_playEnmAnimTop(Hook_Fx.orig_playEnmAnimTop orig, Fx self, String id,
        double x, double y, int dir, double? scale, double? speed, bool? stop, Ref<bool> loop)
    {
        var particle = orig(self, id, x, y, dir, scale, speed, stop, loop);
        this.QueueTextureAnimation(self, particle);
        return particle;
    }

    private void QueueTextureAnimation(Fx fx, HParticle? particle)
    {
        if (!this.particles.CapturingComposite && !this.particles.CapturingBlood && this.origins.Owner != null && particle != null)
        {
            var canQueueTextureAnimation = this.pendingTextureAnimations.Count < HeroVisualEffectData.MaxEffectsPerUpload
            && !this.pendingTextureAnimations.Any(entry => ReferenceEquals(entry.Particle, particle));
            if (canQueueTextureAnimation)
            {
                this.pendingTextureAnimations.Add((fx, particle));
            }
        }
    }

    private void RecordWeaponSprite(Hero? hero, Fx fx, HSprite? sprite)
    {
        if (!this.particles.CanRecordVisualEffect(hero, fx) || hero == null || sprite is not { destroyed: false })
        {
            return;
        }

        var isOutsideWeaponAtlas = sprite.lib?.HashlinkPointer != Assets.Class.fxWeapon?.HashlinkPointer;
        if (isOutsideWeaponAtlas)
        {
            return;
        }

        var parent = sprite.parent;
        var attached = parent != null && parent.HashlinkPointer == hero.spr?.HashlinkPointer;
        var hasUnrelatedSpriteParent = !attached && (!ReferenceEquals(hero, this.origins.Owner) || parent == null
            || parent.HashlinkPointer != hero._level?.scroller?.HashlinkPointer);
        if (hasUnrelatedSpriteParent)
        {
            return;
        }

        var anim = sprite.get_anim();
        if (anim?.stack == null || anim.stack.length == 0 || anim.stack.getDyn(0) is not AnimInstance instance
            || instance.group == null)
        {
            return;
        }

        var reverseOrPaused = instance.reverse || instance.paused;
        if (reverseOrPaused)
        {
            return;
        }

        HeroEffectGradient? gradient = null;
        if (sprite.getShader(GradientHiLo.Class) is GradientHiLo colors)
        {
            var low = colors.loColor__;
            var high = low == null ? null : colors.hiColor__;
            if (low != null && high != null)
            {
                gradient = new HeroEffectGradient(PackColor(low.x, low.y, low.z),
                    PackColor(high.x, high.y, high.z), colors.scale__);
            }
        }

        var (pivotMode, pivotX, pivotY) = CapturePivot(sprite.pivot);
        this.RecordSpriteEffect(hero, new HeroSpriteEffect(HeroEffectAtlas.Weapon, instance.group.ToString(),
            instance.animCursor + instance.curFrameCpt, instance.speed * anim.genSpeed,
            sprite.x, sprite.y, sprite.rotation, sprite.scaleX, sprite.scaleY, sprite.alpha,
            attached, CaptureBlend(sprite.blendMode), gradient, pivotX, pivotY, PivotMode: pivotMode));
    }

    private void RecordTextureAnimation(Hero? hero, Fx fx, HParticle? particle)
    {
        if (!this.particles.CanRecordVisualEffect(hero, fx) || hero == null || particle is not { animLoop: false, animStop: false }
            || particle.animId == null)
        {
            return;
        }

        var animLibIsMissing = particle.animLib == null;
        if (animLibIsMissing)
        {
            return;
        }

        var assets = Assets.Class;
        HeroEffectAtlas? atlas = particle.animLib switch
        {
            var library when library == assets.fx => HeroEffectAtlas.Common,
            var library when library == assets.fxWeapon => HeroEffectAtlas.Weapon,
            var library when library == assets.fxEnemy => HeroEffectAtlas.Enemy,
            var library when library == assets.gameElements => HeroEffectAtlas.GameElements,
            _ => null,
        };
        if (atlas == null)
        {
            return;
        }
        this.RecordSpriteEffect(hero, new HeroSpriteEffect(atlas.Value, particle.animId.ToString(),
            particle.animCursor, particle.animSpd, particle.x, particle.y, particle.rotation,
            particle.scaleX, particle.scaleY, particle.a, false, CaptureBlend(particle.batch?.blendMode),
            null, particle.animXr, particle.animYr, PackColor(particle.r, particle.g, particle.b), HeroEffectPivotMode.Ratio));
    }

    private HParticle Hook_Fx_playParticleAnim(Hook_Fx.orig_playParticleAnim orig, Fx self, HParticle particle,
        SpriteLib library, String id, int dir, Ref<double> scaleX, Ref<double> scaleY, Ref<double> speed,
        Ref<double> alpha, Ref<bool> loop, Ref<double> loopDuration)
    {
        var animation = orig(self, particle, library, id, dir, scaleX, scaleY, speed, alpha, loop, loopDuration);
        this.QueueTextureAnimation(self, animation);
        return animation;
    }

    private void RecordSpriteEffect(Hero hero, HeroSpriteEffect sprite)
        => EventSystem.BroadcastEvent<IOnHeroVisualEffect, IOnHeroVisualEffect.Sample>(
            new(this.actions, hero, new HeroVisualEffectData(HeroVisualEffectKind.Sprite, sprite)));

    internal static (HeroEffectPivotMode Mode, double X, double Y) CapturePivot(SpritePivot? pivot) => pivot switch
    {
        { isUndefined: false, usingFactor: true } => (HeroEffectPivotMode.Ratio, pivot.centerFactorX, pivot.centerFactorY),
        { isUndefined: false } => (HeroEffectPivotMode.Pixels, pivot.coordX, pivot.coordY),
        _ => (HeroEffectPivotMode.AtlasDefault, 0, 0),
    };

    internal static HeroEffectBlend CaptureBlend(dc.h2d.BlendMode? blend) => blend switch
    {
        dc.h2d.BlendMode.Add => HeroEffectBlend.Add,
        dc.h2d.BlendMode.AlphaAdd => HeroEffectBlend.AlphaAdd,
        dc.h2d.BlendMode.SoftAdd => HeroEffectBlend.SoftAdd,
        _ => HeroEffectBlend.Alpha,
    };

    internal static int PackColor(double red, double green, double blue)
    {
        static int Channel(double value) => (int)System.Math.Round(System.Math.Clamp(value, 0, 1) * 255);
        return (Channel(red) << 16) | (Channel(green) << 8) | Channel(blue);
    }

    public void Dispose() => this.hooks.Dispose();
}
