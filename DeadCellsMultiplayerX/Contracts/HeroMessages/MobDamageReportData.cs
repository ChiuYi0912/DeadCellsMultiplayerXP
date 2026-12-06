namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using MessagePack;

[MessagePackObject]
public sealed record MobDamageReportData(
    [property: Key(0)] uint MobNetId,
    [property: Key(1)] int Damage,
    [property: Key(2)] bool Critical,
    [property: Key(3)] bool PhysicalAffect);
