namespace DeadCellsMultiplayerX.Contracts.Loot;

using DeadCellsMultiplayerX.Contracts.Actions;
using MessagePack;

public enum LootKind
{
    Gold = 1,
    Gem = 2,
    Cell = 3,
    Equipment = 4,
}

[MessagePackObject]
public sealed class LootSpawnData
{
    [Key(0)] public LootKind Kind { get; set; }
    [Key(1)] public int Cx { get; set; }
    [Key(2)] public int Cy { get; set; }
    [Key(3)] public int Amount { get; set; }
    [Key(4)] public ItemRef? Item { get; set; }
    [Key(5)] public bool Combo { get; set; }
    [Key(6)] public int? CellColor { get; set; }
    [Key(7)] public double CellScale { get; set; } = 1;
    [Key(8)] public bool CellHasLight { get; set; } = true;
    [Key(9)] public bool CellDisableStats { get; set; }
}
