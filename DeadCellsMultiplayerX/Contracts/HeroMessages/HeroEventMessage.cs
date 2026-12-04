namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using MessagePack;

[MessagePackObject]
public sealed class HeroEventMessage
{
    [Key(0)] public int Epoch { get; set; }
    [Key(1)] public long EventId { get; set; }
    [Key(2)] public long CommandId { get; set; }
    [Key(3)] public string CasterGuid { get; set; } = string.Empty;
    [Key(4)] public long ServerTimeMs { get; set; }
    [Key(5)] public string LevelId { get; set; } = string.Empty;
    [Key(6)] public int SubLevelIndex { get; set; } = -1;
    [Key(7)] public uint TypeId { get; set; }
    [Key(8)] public byte[] Payload { get; set; } = [];
    [Key(9)] public int HeroGeneration { get; set; }
}
