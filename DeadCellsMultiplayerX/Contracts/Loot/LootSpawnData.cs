namespace DeadCellsMultiplayerX.Contracts.Loot;

using MessagePack;

public enum LootKind
{
    Gold = 1,
    Gem = 2,
    Cell = 3,
    Blueprint = 4,
    BossRushBlueprint = 5,
    Ammo = 6,
    Heal = 7,
    Heart = 8,
    BossCell = 9,
    PreciousItem = 10,
    ComboMultiplier = 11,
    ItemDrop = 12,
}

[MessagePackObject]
public sealed class LootSpawnData
{
    [Key(0)] public LootKind Kind { get; set; }
    [Key(1)] public int Cx { get; set; }
    [Key(2)] public int Cy { get; set; }
    [Key(3)] public int Amount { get; set; }
    [Key(5)] public bool Combo { get; set; }
    [Key(6)] public int? CellColor { get; set; }
    [Key(7)] public double CellScale { get; set; } = 1;
    [Key(8)] public bool CellHasLight { get; set; } = true;
    [Key(9)] public bool CellDisableStats { get; set; }
    [Key(10)] public string? ItemId { get; set; }
    [Key(11)] public byte[]? NativeItem { get; set; }
    [Key(12)] public double HealPercent { get; set; }
    [Key(13)] public bool BigHeart { get; set; }
    [Key(14)] public int BlueprintPartRarity { get; set; }
    [Key(15)] public bool FlawlessBlueprint { get; set; }
    [Key(16)] public int ComboColor { get; set; }
    [Key(17)] public bool PickOnTouch { get; set; }
    [Key(18)] public bool LongPressPickup { get; set; }
}
