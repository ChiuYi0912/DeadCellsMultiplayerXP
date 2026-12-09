namespace DeadCellsMultiplayerX.Contracts.Entities;

using MessagePack;

[MessagePackObject]
public readonly record struct DoorState(
    [property: Key(0)] bool Closed,
    [property: Key(1)] bool Locked,
    [property: Key(2)] bool Broken,
    [property: Key(3)] bool Breakable,
    [property: Key(4)] int Life,
    [property: Key(5)] int Direction,
    [property: Key(6)] byte Openness,
    [property: Key(7)] int Repaid,
    [property: Key(8)] double? FrozenTime);

[MessagePackObject]
public sealed class DoorStateReportData
{
    [Key(0)] public uint NetId { get; init; }
    [Key(1)] public DoorState Previous { get; init; }
    [Key(2)] public DoorState State { get; init; }
    [Key(3)] public DoorTriggerKey? ConsumedTrigger { get; init; }
}

public enum DoorTriggerKind : byte
{
    PressurePlate,
    HiddenTrigger,
}

[MessagePackObject]
public readonly record struct DoorTriggerKey(
    [property: Key(0)] DoorTriggerKind Kind,
    [property: Key(1)] int Cx,
    [property: Key(2)] int Cy,
    [property: Key(3)] string? TriggerId);
