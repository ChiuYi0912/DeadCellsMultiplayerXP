namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using MessagePack;

public enum HeroVisualEffectKind : byte
{
    Sprite = 1,
    Particle = 2,
}

public enum HeroEffectAtlas : byte
{
    Weapon = 1,
    Common = 2,
    Enemy = 3,
    GameElements = 4,
}

public enum HeroEffectBlend : byte
{
    Alpha,
    Add,
    AlphaAdd,
    SoftAdd,
}

public enum HeroEffectPivotMode : byte
{
    AtlasDefault,
    Ratio,
    Pixels,
}

[MessagePackObject]
public sealed record HeroVisualEffectData(
    [property: Key(0)] HeroVisualEffectKind Kind,
    [property: Key(1)] HeroSpriteEffect? Sprite = null,
    [property: Key(2)] HeroParticleEffect? Particle = null)
{
    internal const int MaxEffectsPerUpload = 12;
    internal const long MaxAgeMs = 1000;

    internal bool IsValid() => this.Kind switch
    {
        HeroVisualEffectKind.Sprite => this.Particle == null && this.Sprite?.IsValid() == true,
        HeroVisualEffectKind.Particle => this.Sprite == null && this.Particle?.IsValid() == true,
        _ => false,
    };
}

[MessagePackObject]
public sealed record HeroSpriteEffect(
    [property: Key(0)] HeroEffectAtlas Atlas,
    [property: Key(1)] string Group,
    [property: Key(2)] double Cursor,
    [property: Key(3)] double Speed,
    [property: Key(4)] double X,
    [property: Key(5)] double Y,
    [property: Key(6)] double Rotation,
    [property: Key(7)] double ScaleX,
    [property: Key(8)] double ScaleY,
    [property: Key(9)] double Alpha,
    [property: Key(10)] bool AttachedToHero,
    [property: Key(11)] HeroEffectBlend Blend,
    [property: Key(12)] HeroEffectGradient? Gradient,
    [property: Key(13)] double PivotX = 0,
    [property: Key(14)] double PivotY = 0,
    [property: Key(15)] int Tint = 0xFFFFFF,
    [property: Key(16)] HeroEffectPivotMode? PivotMode = null)
{
    internal HeroEffectPivotMode EffectivePivotMode => this.PivotMode
        ?? (this.Atlas == HeroEffectAtlas.Common ? HeroEffectPivotMode.Ratio : HeroEffectPivotMode.AtlasDefault);

    internal bool IsValid()
        => this.Atlas is >= HeroEffectAtlas.Weapon and <= HeroEffectAtlas.GameElements
            && this.Blend is >= HeroEffectBlend.Alpha and <= HeroEffectBlend.SoftAdd
            && this.Group is { Length: > 0 and <= 96 }
            && this.Cursor is >= 0 and <= 512 && this.Speed is > 0 and <= 32
            && this.X is >= -1_000_000 and <= 1_000_000 && this.Y is >= -1_000_000 and <= 1_000_000
            && (!this.AttachedToHero || (Math.Abs(this.X) <= 1024 && Math.Abs(this.Y) <= 1024))
            && this.Rotation is >= -100 and <= 100
            && this.ScaleX is >= -16 and <= 16 && this.ScaleY is >= -16 and <= 16
            && this.Alpha is >= 0 and <= 1 && this.Tint is >= 0 and <= 0xFFFFFF
            && this.HasValidPivot()
            && (this.Gradient == null || this.Gradient.IsValid());

    private bool HasValidPivot() => this.EffectivePivotMode switch
    {
        HeroEffectPivotMode.AtlasDefault => true,
        HeroEffectPivotMode.Ratio => this.PivotX is >= -4 and <= 4 && this.PivotY is >= -4 and <= 4,
        HeroEffectPivotMode.Pixels => this.PivotX is >= -4096 and <= 4096 && this.PivotY is >= -4096 and <= 4096,
        _ => false,
    };
}

[MessagePackObject]
public sealed record HeroEffectGradient(
    [property: Key(0)] int LowColor,
    [property: Key(1)] int HighColor,
    [property: Key(2)] double Scale)
{
    internal bool IsValid() => this.LowColor is >= 0 and <= 0xFFFFFF
        && this.HighColor is >= 0 and <= 0xFFFFFF && this.Scale is >= 0 and <= 16;
}
