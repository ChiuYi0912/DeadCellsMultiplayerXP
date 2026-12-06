namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using MessagePack;

[MessagePackObject]
public sealed record MobKillReportData([property: Key(0)] uint MobNetId);
