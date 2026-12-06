namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using MessagePack;

[MessagePackObject]
public sealed record MobKillResultData(
    [property: Key(0)] uint MobNetId,
    [property: Key(1)] long ActionId,
    [property: Key(2)] bool Restore);
