namespace DeadCellsMultiplayerX.Contracts.Loot;

using MessagePack;

[MessagePackObject]
public sealed class GoldNuggetRequestData
{
    [Key(0)] public int Cx { get; set; }
    [Key(1)] public int Cy { get; set; }
}

[MessagePackObject]
public readonly record struct GoldNuggetPosition(
    [property: Key(0)] string LevelId,
    [property: Key(1)] int SubLevelIndex,
    [property: Key(2)] int Cx,
    [property: Key(3)] int Cy);
