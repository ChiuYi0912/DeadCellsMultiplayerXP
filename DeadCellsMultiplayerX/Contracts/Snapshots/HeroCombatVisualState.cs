namespace DeadCellsMultiplayerX.Contracts.Snapshots;

using MessagePack;
using DeadCellsMultiplayerX.Contracts.HeroMessages;

[MessagePackObject]
public sealed record HeroCombatVisualState(
    [property: Key(0)] double X,
    [property: Key(1)] double Y,
    [property: Key(2)] double Rotation,
    [property: Key(3)] double ScaleX,
    [property: Key(4)] double ScaleY,
    [property: Key(5)] double Alpha,
    [property: Key(6)] bool Visible,
    [property: Key(7)] HeroEffectPivotMode PivotMode = HeroEffectPivotMode.AtlasDefault,
    [property: Key(8)] double PivotX = 0,
    [property: Key(9)] double PivotY = 0,
    [property: Key(10)] HeroEffectBlend Blend = HeroEffectBlend.Alpha,
    [property: Key(11)] int Tint = 0xFFFFFF)
{
    internal bool IsValid() => Math.Abs(this.X) <= 1_000_000 && Math.Abs(this.Y) <= 1_000_000
        && Math.Abs(this.Rotation) <= 1_000_000 && Math.Abs(this.ScaleX) <= 128 && Math.Abs(this.ScaleY) <= 128
        && this.Alpha is >= 0 and <= 1 && Enum.IsDefined(this.PivotMode)
        && Math.Abs(this.PivotX) <= 4096 && Math.Abs(this.PivotY) <= 4096
        && Enum.IsDefined(this.Blend) && this.Tint is >= 0 and <= 0xFFFFFF;
}
