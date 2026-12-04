namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using MessagePack;

[MessagePackObject]
public sealed class HeroCommandMessage
{
    [Key(0)] public int Epoch { get; set; }
    [Key(1)] public long CommandId { get; set; }
    [Key(2)] public long ClientTimeMs { get; set; }
    [Key(3)] public string LevelId { get; set; } = string.Empty;
    [Key(4)] public int SubLevelIndex { get; set; } = -1;
    [Key(5)] public uint TypeId { get; set; }
    [Key(6)] public byte[] Payload { get; set; } = [];
    [Key(7)] public long ActionId { get; set; }
    [Key(8)] public int HeroGeneration { get; set; }
    [Key(9)] public HeroExecutionState? ReleasePose { get; set; }
    [Key(10)] public long? RequiredLoadoutFrame { get; set; }
}
