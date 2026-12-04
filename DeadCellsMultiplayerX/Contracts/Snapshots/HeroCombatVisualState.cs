namespace DeadCellsMultiplayerX.Contracts.Snapshots;

using MessagePack;

[MessagePackObject]
public sealed record HeroCombatVisualState(
    [property: Key(0)] double X,
    [property: Key(1)] double Y,
    [property: Key(2)] double Rotation,
    [property: Key(3)] double ScaleX,
    [property: Key(4)] double ScaleY,
    [property: Key(5)] double Alpha,
    [property: Key(6)] bool Visible);
