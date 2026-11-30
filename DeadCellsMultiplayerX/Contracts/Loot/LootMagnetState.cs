namespace DeadCellsMultiplayerX.Contracts.Loot;

using MessagePack;

[MessagePackObject]
public sealed record LootMagnetState(
    [property: Key(0)] string TargetGuid,
    [property: Key(1)] uint Revision,
    [property: Key(2)] bool InFlight);
