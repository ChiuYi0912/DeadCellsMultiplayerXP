namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

using dc;
using dc.en;
using dc.hl.types;
using dc.libs.heaps;
using dc.libs.heaps.slib;
using dc.libs.heaps.slib._AnimManager;
using dc.shader;
using dc.tool;
using dc.tool.skill;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using Hashlink.Virtuals;
using HaxeProxy.Runtime;
using WeaponSkillInfo = Hashlink.Virtuals.virtual_animId_animSpd_area_breachBonus_canCrit_charge_coolDown_critMul_dynamicCharge_earlyCombo_fxId_fxProps_glowColor_hitFrame_lockCtrlAfter_onionSkinFrame_onionSkinOffX_power_props_sfxCharge_sfxHit_sfxProps_sfxRelease_;

internal sealed partial class LocalHeroActionRecorder
{
    private Hero? weaponEffectOwner;
    private readonly List<(Fx Fx, HParticle Particle)> pendingTextureAnimations = [];

    private void RegisterVisualEffectHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_OldSkill.execute += this.Hook_OldSkill_execute,
            () => Hook_OldSkill.execute -= this.Hook_OldSkill_execute
        );
        group.Subscribe(
            () => Hook_Weapon.dynOnFxFrame += this.Hook_Weapon_dynOnFxFrame,
            () => Hook_Weapon.dynOnFxFrame -= this.Hook_Weapon_dynOnFxFrame
        );
        group.Subscribe(
            () => Hook_Fx.playWeaponAnimFromObject += this.Hook_Fx_playWeaponAnimFromObject,
            () => Hook_Fx.playWeaponAnimFromObject -= this.Hook_Fx_playWeaponAnimFromObject
        );
        group.Subscribe(
            () => Hook_Fx.playWeaponFx += this.Hook_Fx_playWeaponFx,
            () => Hook_Fx.playWeaponFx -= this.Hook_Fx_playWeaponFx
        );
        group.Subscribe(
            () => Hook_Fx.playAnim += this.Hook_Fx_playAnim,
            () => Hook_Fx.playAnim -= this.Hook_Fx_playAnim
        );
        group.Subscribe(
            () => Hook_Fx.playAnimOld += this.Hook_Fx_playAnimOld,
            () => Hook_Fx.playAnimOld -= this.Hook_Fx_playAnimOld
        );
        group.Subscribe(
            () => Hook_Fx.playParticleAnim += this.Hook_Fx_playParticleAnim,
            () => Hook_Fx.playParticleAnim -= this.Hook_Fx_playParticleAnim
        );
        group.Subscribe(
            () => Hook_Fx.playEnmAnim += this.Hook_Fx_playEnmAnim,
            () => Hook_Fx.playEnmAnim -= this.Hook_Fx_playEnmAnim
        );
        group.Subscribe(
            () => Hook_Fx.playEnmAnimTop += this.Hook_Fx_playEnmAnimTop,
            () => Hook_Fx.playEnmAnimTop -= this.Hook_Fx_playEnmAnimTop
        );
    }

    private void Hook_OldSkill_execute(Hook_OldSkill.orig_execute orig, OldSkill skill, double? ratio)
    {
        if (skill.owner is Hero hero && (skill is WeaponSkill || this.preparing.ContainsKey(skill)) && this.CanRecord(hero))
        {
            this.WithWeaponEffectOwner(hero, () => orig(skill, ratio), this.FindKillAction(skill));
            return;
        }
        orig(skill, ratio);
    }

    private void Hook_Weapon_dynOnFxFrame(Hook_Weapon.orig_dynOnFxFrame orig, Weapon weapon,
        WeaponSkill skill, WeaponSkillInfo info)
    {
        var hero = weapon.owner;
        if (hero != null && this.CanRecord(hero))
        {
            this.WithWeaponEffectOwner(hero, () => orig(weapon, skill, info), this.FindKillAction(skill));
            return;
        }
        orig(weapon, skill, info);
    }

    private void WithWeaponEffectOwner(Hero? owner, Action execute, KillAction? action = null)
    {
        var previous = this.weaponEffectOwner;
        var previousAction = this.activeKillAction;
        this.weaponEffectOwner = owner != null && this.CanRecord(owner) ? owner : null;
        this.activeKillAction = this.weaponEffectOwner != null ? action ?? previousAction : null;
        try
        {
            execute();
        }
        finally
        {
            this.weaponEffectOwner = previous;
            this.activeKillAction = previousAction;
            if (previous == null && this.pendingTextureAnimations.Count > 0)
            {
                // Callers can change the returned particle's transform and tint after playAnim.
                var effects = this.pendingTextureAnimations.ToArray();
                this.pendingTextureAnimations.Clear();
                foreach (var (fx, particle) in effects)
                {
                    this.RecordTextureAnimation(owner, fx, particle);
                }
            }
        }
    }

    private HSprite Hook_Fx_playWeaponAnimFromObject(Hook_Fx.orig_playWeaponAnimFromObject orig,
        Fx self, dc.h2d.Object parent, WeaponSkillInfo info, double attackSpeed,
        double? x, double? y, String customId, int? innerColor, int? outerColor)
    {
        var sprite = orig(self, parent, info, attackSpeed, x, y, customId, innerColor, outerColor);
        this.RecordWeaponSprite(this.LocalHero, self, sprite);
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
        var hero = this.weaponEffectOwner;
        if (this.capturingBloodParticles && hero != null)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.BloodHit, x, y, Direction: dir));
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
        if (!this.capturingCompositeParticle && !this.capturingBloodParticles && this.weaponEffectOwner != null && particle != null
            && this.pendingTextureAnimations.Count < HeroVisualEffectData.MaxEffectsPerUpload
            && !this.pendingTextureAnimations.Any(entry => ReferenceEquals(entry.Particle, particle)))
        {
            this.pendingTextureAnimations.Add((fx, particle));
        }
    }

    private bool CanRecordVisualEffect(Hero? hero, Fx fx)
        => !this.capturingCompositeParticle && hero != null && this.CanRecord(hero) && this.session.CanUploadFrames
            && hero._level?.fx?.HashlinkPointer == fx.HashlinkPointer;

    private void RecordWeaponSprite(Hero? hero, Fx fx, HSprite? sprite)
    {
        if (!this.CanRecordVisualEffect(hero, fx) || hero == null || sprite is not { destroyed: false }
            || sprite.lib?.HashlinkPointer != Assets.Class.fxWeapon?.HashlinkPointer)
        {
            return;
        }

        var parent = sprite.parent;
        var attached = parent != null && parent.HashlinkPointer == hero.spr?.HashlinkPointer;
        if (!attached && (!ReferenceEquals(hero, this.weaponEffectOwner) || parent == null
            || parent.HashlinkPointer != hero._level?.scroller?.HashlinkPointer))
        {
            return;
        }

        var anim = sprite.get_anim();
        if (anim?.stack == null || anim.stack.length == 0 || anim.stack.getDyn(0) is not AnimInstance instance
            || instance.group == null || instance.reverse || instance.paused)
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
        if (!this.CanRecordVisualEffect(hero, fx) || hero == null || particle is not { animLoop: false, animStop: false }
            || particle.animId == null || particle.animLib == null)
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
        => this.session.RecordHeroVisualEffect(hero, new HeroVisualEffectData(HeroVisualEffectKind.Sprite, sprite));

    private static (HeroEffectPivotMode Mode, double X, double Y) CapturePivot(SpritePivot? pivot) => pivot switch
    {
        { isUndefined: false, usingFactor: true } => (HeroEffectPivotMode.Ratio, pivot.centerFactorX, pivot.centerFactorY),
        { isUndefined: false } => (HeroEffectPivotMode.Pixels, pivot.coordX, pivot.coordY),
        _ => (HeroEffectPivotMode.AtlasDefault, 0, 0),
    };

    private static HeroEffectBlend CaptureBlend(dc.h2d.BlendMode? blend) => blend switch
    {
        dc.h2d.BlendMode.Add => HeroEffectBlend.Add,
        dc.h2d.BlendMode.AlphaAdd => HeroEffectBlend.AlphaAdd,
        dc.h2d.BlendMode.SoftAdd => HeroEffectBlend.SoftAdd,
        _ => HeroEffectBlend.Alpha,
    };

    private static int PackColor(double red, double green, double blue)
    {
        static int Channel(double value) => (int)System.Math.Round(System.Math.Clamp(value, 0, 1) * 255);
        return (Channel(red) << 16) | (Channel(green) << 8) | Channel(blue);
    }

}
