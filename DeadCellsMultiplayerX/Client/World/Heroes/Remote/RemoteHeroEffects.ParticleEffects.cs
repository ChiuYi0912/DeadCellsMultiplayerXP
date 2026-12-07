namespace DeadCellsMultiplayerX.Client.World.Heroes.Remote;

using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Networking.Time;
using HaxeProxy.Runtime;

internal sealed partial class RemoteHeroEffects
{
    private bool PlayParticleEffect(long atMs, HeroParticleEffect effect)
    {
        var ageMs = this.owner.SyncedTimeMs - atMs - SnapshotTiming.INTERPOLATION_DELAY_MS;
        var maxAge = effect.IsContinuous
            ? HeroParticleEffect.MaxTrailAgeMs : HeroParticleEffect.MaxBurstAgeMs;
        var fx = this.owner._level?.fx;
        if (fx == null || ageMs >= maxAge)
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
                if (dc.Main.Class.ME?.options?.noBlood == true)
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
