namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Heroes.Remote;

using dc.h2d;
using dc.libs.heaps.slib._AnimManager;
using dc.libs.heaps.slib;
using dc.shader;
using dc;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Networking.Time;
using HaxeProxy.Runtime;
using ModCore.Utilities;

internal sealed class RemoteHeroEffects(RemoteHero owner)
{
    private const int MaxActiveVisualEffects = 32;
    private readonly List<(HSprite Sprite, long ExpiresAtMs)> visualEffects = [];

    public bool Present(ShieldControlledData data)
    {
        var isNotActiveOrSlotOutsideRange = !owner.IsActive || data.Slot is < 0 or > 1;
        if (isNotActiveOrSlotOutsideRange)
        {
            return false;
        }
        var phaseMatchesParryStart = data.Phase == ShieldIntentKind.ParryStart;
        if (phaseMatchesParryStart)
        {
            this.PlayParryEffects(withText: false);
        }
        return data.Phase is ShieldIntentKind.HoldStart or ShieldIntentKind.HoldEnd
            or ShieldIntentKind.ParryStart or ShieldIntentKind.ParryEnd;
    }

    public bool Present(MobAttackObservedData data)
    {
        if (!owner.IsActive)
        {
            return false;
        }
        var dataResultMatchesRange = data.Result is MobAttackResultKind.Blocked or MobAttackResultKind.Parried;
        if (dataResultMatchesRange)
        {
            this.PlayParryEffects(data.Result == MobAttackResultKind.Parried);
        }
        return true;
    }

    public bool Present(HeroEventMessage message, HeroVisualEffectData data)
    {
        var isNotActiveOrNotDataIsValid = !owner.IsActive || !data.IsValid();
        if (isNotActiveOrNotDataIsValid)
        {
            return false;
        }

        switch (data.Kind)
        {
            case HeroVisualEffectKind.Sprite:
                var sprite = data.Sprite;
                return sprite != null && this.PlaySpriteEffect(message.ServerTimeMs, sprite);
            case HeroVisualEffectKind.Particle:
                var particle = data.Particle;
                return particle != null && this.PlayParticleEffect(message.ServerTimeMs, particle);
            default:
                return false;
        }
    }

    private void PlayParryEffects(bool withText)
    {
        var level = owner._level;
        if (level?.fx == null)
        {
            return;
        }
        if (withText)
        {
            _ = owner.popText("Parade !".AsHaxeString(), 65535);
        }
        level.fx.shieldParryStart(owner, 4480637, null);
        level.fx.frontShieldHit(owner, 6921449);
    }

    private bool PlaySpriteEffect(long atMs, HeroSpriteEffect effect)
    {
        var now = owner.SyncedTimeMs;
        var ageMs = System.Math.Max(0, now - atMs - SnapshotTiming.INTERPOLATION_DELAY_MS);
        var ageMsAtLeastMaxAgeMs = ageMs >= HeroVisualEffectData.MaxAgeMs;
        if (ageMsAtLeastMaxAgeMs)
        {
            return false;
        }

        var parent = effect.AttachedToHero ? (Object?)owner.spr : owner._level?.scroller;
        var assets = Assets.Class;
        var library = effect.Atlas switch
        {
            HeroEffectAtlas.Weapon => assets.fxWeapon,
            HeroEffectAtlas.Common => assets.fx,
            HeroEffectAtlas.Enemy => assets.fxEnemy,
            HeroEffectAtlas.GameElements => assets.gameElements,
            _ => null,
        };
        var group = effect.Group.AsHaxeString();
        if (parent == null || library?.groups?.get(group) is not LibGroup clip || clip.anim == null)
        {
            return false;
        }

        var ticksPerSecond = System.Math.Clamp(dc.hxd.Timer.Class.wantedFPS, 1, 240);
        var cursor = effect.Cursor + (ageMs * ticksPerSecond * effect.Speed / 1000);
        var cursorAtLeastLength = cursor >= clip.anim.length;
        if (cursorAtLeastLength)
        {
            return false;
        }

        var sprite = new HSprite(library, group, Ref<int>.In(0), null);
        var tracked = false;
        try
        {
            sprite.x = effect.X;
            sprite.y = effect.Y;
            sprite.rotation = effect.Rotation;
            sprite.scaleX = effect.ScaleX;
            sprite.scaleY = effect.ScaleY;
            sprite.alpha = effect.Alpha;
            sprite.blendMode = effect.Blend switch
            {
                HeroEffectBlend.Add => new BlendMode.Add(),
                HeroEffectBlend.AlphaAdd => new BlendMode.AlphaAdd(),
                HeroEffectBlend.SoftAdd => new BlendMode.SoftAdd(),
                _ => new BlendMode.Alpha(),
            };
            var gradient = effect.Gradient;
            if (gradient != null)
            {
                sprite.addShader(new GradientHiLo(gradient.LowColor, gradient.HighColor, gradient.Scale));
            }
            var tint = effect.Tint != 0xFFFFFF ? sprite.color : null;
            if (tint != null)
            {
                tint.x = ((effect.Tint >> 16) & 0xFF) / 255.0;
                tint.y = ((effect.Tint >> 8) & 0xFF) / 255.0;
                tint.z = (effect.Tint & 0xFF) / 255.0;
            }
            var pivotMode = effect.EffectivePivotMode;
            var pivotModeDiffersFromAtlasDefault = pivotMode != HeroEffectPivotMode.AtlasDefault;
            if (pivotModeDiffersFromAtlasDefault)
            {
                var pivot = sprite.pivot ?? new SpritePivot();
                var usesRatio = pivotMode == HeroEffectPivotMode.Ratio;
                pivot.isUndefined = false;
                pivot.usingFactor = usesRatio;
                if (usesRatio)
                {
                    pivot.centerFactorX = effect.PivotX;
                    pivot.centerFactorY = effect.PivotY;
                }
                else
                {
                    pivot.coordX = effect.PivotX;
                    pivot.coordY = effect.PivotY;
                }
                sprite.pivot = pivot;
            }

            var animation = sprite.get_anim();
            _ = animation.play(group, 1, false);
            var lengthIsZero = animation.stack.length == 0;
            if (lengthIsZero || animation.stack.getDyn(0) is not AnimInstance playing)
            {
                return false;
            }
            var frame = (int)cursor;
            _ = animation.setFrame(frame);
            playing.curFrameCpt = cursor - frame;
            playing.speed = effect.Speed;
            _ = animation.killAfterPlay();
            var isEffectLimitReached = this.visualEffects.Count >= MaxActiveVisualEffects;
            if (isEffectLimitReached)
            {
                this.RemoveVisualEffect(0);
            }

            parent.addChild(sprite);
            this.visualEffects.Add((sprite, atMs + SnapshotTiming.INTERPOLATION_DELAY_MS + HeroVisualEffectData.MaxAgeMs));
            tracked = true;
            return true;
        }
        finally
        {
            var shouldRemove = !tracked && !sprite.destroyed;
            if (shouldRemove)
            {
                sprite.remove();
            }
        }
    }

    public void Tick(long nowMs)
    {
        for (var i = this.visualEffects.Count - 1; i >= 0; i--)
        {
            var (sprite, expiresAt) = this.visualEffects[i];
            var shouldRemoveVisualEffect = sprite.destroyed || nowMs >= expiresAt;
            if (shouldRemoveVisualEffect)
            {
                this.RemoveVisualEffect(i);
            }
        }
    }

    public void Clear()
    {
        while (this.visualEffects.Count > 0)
        {
            this.RemoveVisualEffect(this.visualEffects.Count - 1);
        }
    }

    private void RemoveVisualEffect(int index)
    {
        var sprite = this.visualEffects[index].Sprite;
        this.visualEffects.RemoveAt(index);
        if (!sprite.destroyed)
        {
            sprite.remove();
        }
    }

    private bool PlayParticleEffect(long atMs, HeroParticleEffect effect)
    {
        var ageMs = owner.SyncedTimeMs - atMs - SnapshotTiming.INTERPOLATION_DELAY_MS;
        var maxAge = effect.IsContinuous
            ? HeroParticleEffect.MaxTrailAgeMs : HeroParticleEffect.MaxBurstAgeMs;
        var fx = owner._level?.fx;
        if (fx == null)
        {
            return false;
        }

        var ageMsAtLeastMaxAge = ageMs >= maxAge;
        if (ageMsAtLeastMaxAge)
        {
            return false;
        }

        var x = effect.X;
        var y = effect.Y;
        var color = effect.Color.GetValueOrDefault();
        switch (effect.Kind)
        {
            case HeroParticleEffectKind.HitLines:
                fx.hitLines(x, y, effect.Direction, color, effect.OnTop,
                    effect.SparkCount is int sparks ? Ref<int>.In(sparks) : Ref<int>.Null,
                    effect.DeflectCount is int deflections ? Ref<int>.In(deflections) : Ref<int>.Null);
                break;
            case HeroParticleEffectKind.BulletHit:
                fx.bulletHit(x, y, effect.Angle, color, effect.LightIntensity);
                break;
            case HeroParticleEffectKind.BulletHitWall:
                fx.bulletHitWall(x, y, color);
                break;
            case HeroParticleEffectKind.BloodHit:
                var isMEOptions = Main.Class.ME?.options?.noBlood == true;
                if (isMEOptions)
                {
                    return false;
                }
                fx.bloodHitFree(x, y, effect.Direction);
                break;
            case HeroParticleEffectKind.Shoot:
                fx.shoot(x, y, effect.Angle, color);
                break;
            case HeroParticleEffectKind.FireSparks:
                fx.fireSparks(x, y, effect.OnTop is bool onTop ? Ref<bool>.In(onTop) : Ref<bool>.Null);
                break;
            case HeroParticleEffectKind.ElectricHit:
                fx.electricHit(x, y, color);
                break;
            case HeroParticleEffectKind.WhipHit:
                fx.whipHit(x, y, color);
                break;
            case HeroParticleEffectKind.SparkBomb:
                fx.sparkBomb(x, y, color);
                break;
            case HeroParticleEffectKind.RadiusExplosion:
                fx.radiusExplosion(x, y, effect.Radius,
                    color, effect.Duration is double duration ? Ref<double>.In(duration) : Ref<double>.Null);
                break;
            case HeroParticleEffectKind.DotsExplosion:
                fx.dotsExplosion(x, y, effect.Radius, color);
                break;
            case HeroParticleEffectKind.FrostExplosion:
                fx.frostExplosion(x, y, effect.Direction, effect.Radius, color);
                break;
            case HeroParticleEffectKind.TailLine:
                var trail = effect.Trail;
                if (trail == null)
                {
                    return false;
                }
                fx.tailLineFree(x, y, trail.EndX, trail.EndY, color, trail.Alpha, trail.Thickness, effect.Duration);
                break;
            case HeroParticleEffectKind.BulletVanish:
                fx.bulletVanish(x, y, effect.Angle, color);
                break;
            case HeroParticleEffectKind.GroundStones:
                fx.groundStones(x, y, effect.Color, effect.Scale);
                break;
            case HeroParticleEffectKind.SolidExplosion:
                fx.solidExplosion(x, y, color, effect.SecondaryColor.GetValueOrDefault(),
                    effect.Scale is double scale ? Ref<double>.In(scale) : Ref<double>.Null,
                    effect.Alpha is double alpha ? Ref<double>.In(alpha) : Ref<double>.Null);
                break;
            case HeroParticleEffectKind.DirtExplosion:
                fx.dirtExplosion(x, y, effect.Radius, color, effect.SecondaryColor.GetValueOrDefault(),
                    effect.OnTop is bool top ? Ref<bool>.In(top) : Ref<bool>.Null);
                break;
            case HeroParticleEffectKind.Deflagration:
                fx.deflagration(x, y, effect.Radius, color, effect.SecondaryColor.GetValueOrDefault(),
                    effect.SkipDots is bool skipDots ? Ref<bool>.In(skipDots) : Ref<bool>.Null,
                    effect.Scale is double intensity ? Ref<double>.In(intensity) : Ref<double>.Null);
                break;
            case HeroParticleEffectKind.LightningBoltWhip:
                var arc = effect.Arc;
                if (arc == null)
                {
                    return false;
                }
                fx.lightningBoltWhip(x, y, arc.EndX, arc.EndY, arc.CurveDistance,
                    color, effect.SecondaryColor.GetValueOrDefault(), arc.HitSomething);
                break;
            default:
                return false;
        }
        return true;
    }
}
