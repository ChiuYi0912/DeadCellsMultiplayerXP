namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using MessagePack;

public enum HeroParticleEffectKind : byte
{
    HitLines = 1,
    BulletHit,
    BulletHitWall,
    BloodHit,
    Shoot,
    FireSparks,
    ElectricHit,
    WhipHit,
    SparkBomb,
    RadiusExplosion,
    DotsExplosion,
    FrostExplosion,
    TailLine,
}

/// <summary>Arguments for one native particle emitter, in level pixel coordinates.</summary>
[MessagePackObject]
public sealed record HeroParticleEffect(
    [property: Key(0)] HeroParticleEffectKind Kind,
    [property: Key(1)] double X,
    [property: Key(2)] double Y,
    [property: Key(3)] int Color = 0,
    [property: Key(4)] int Direction = 0,
    [property: Key(5)] double Angle = 0,
    [property: Key(6)] double Radius = 0,
    [property: Key(7)] double? Duration = null,
    [property: Key(8)] double? LightIntensity = null,
    [property: Key(9)] bool? OnTop = null,
    [property: Key(10)] int? SparkCount = null,
    [property: Key(11)] int? DeflectCount = null,
    [property: Key(12)] HeroParticleTrail? Trail = null)
{
    internal const int MaxTrailsPerUpload = 4;
    internal const long MaxBurstAgeMs = 300;
    internal const long MaxTrailAgeMs = 150;

    internal bool IsValid()
    {
        if (this.Kind is < HeroParticleEffectKind.HitLines or > HeroParticleEffectKind.TailLine
            || !IsCoordinate(this.X) || !IsCoordinate(this.Y)
            || this.Color is < 0 or > 0xFFFFFF || this.Direction is < -1 or > 1
            || this.Angle is not (>= -32 and <= 32) || this.Radius is not (>= 0 and <= 512)
            || this.Duration is not (null or (>= 0 and <= 4))
            || this.LightIntensity is not (null or (>= 0 and <= 8))
            || this.SparkCount is not (null or (>= 0 and <= 32))
            || this.DeflectCount is not (null or (>= 0 and <= 32)))
        {
            return false;
        }

        return this.Kind == HeroParticleEffectKind.TailLine
            ? this.Trail?.IsValid(this.X, this.Y) == true
            : this.Trail == null;
    }

    internal static bool IsCoordinate(double value) => value is >= -1_000_000 and <= 1_000_000;
}

[MessagePackObject]
public sealed record HeroParticleTrail(
    [property: Key(0)] double EndX,
    [property: Key(1)] double EndY,
    [property: Key(2)] double Alpha,
    [property: Key(3)] double Thickness)
{
    internal bool IsValid(double startX, double startY)
    {
        var dx = this.EndX - startX;
        var dy = this.EndY - startY;
        return HeroParticleEffect.IsCoordinate(this.EndX) && HeroParticleEffect.IsCoordinate(this.EndY)
            && (dx * dx) + (dy * dy) is > 0 and <= (384 * 384)
            && this.Alpha is > 0 and <= 1 && this.Thickness is > 0 and <= 32;
    }
}
