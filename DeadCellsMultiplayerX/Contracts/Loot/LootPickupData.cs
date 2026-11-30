namespace DeadCellsMultiplayerX.Contracts.Loot;

using DeadCellsMultiplayerX.Contracts.Actions;
using MessagePack;

[MessagePackObject]
public sealed class LootPickupData
{
    [Key(0)] public uint NetId { get; set; }
}

[MessagePackObject]
public sealed class MobLootRequestData
{
    [Key(0)] public uint SourceNetId { get; set; }
}

[MessagePackObject]
public sealed class LootPickedUpData
{
    [Key(0)] public uint NetId { get; set; }
    [Key(1)] public int Gold { get; set; }
    [Key(2)] public int Cells { get; set; }
    [Key(3)] public ItemRef? Item { get; set; }
    [Key(4)] public int Slot { get; set; }
    [Key(5)] public int ComboGold { get; set; }
}

[MessagePackObject]
public sealed class LootAward
{
    [Key(0)] public long Id { get; set; }
    [Key(1)] public string WinnerGuid { get; set; } = string.Empty;
    [Key(2)] public LootPickedUpData Reward { get; set; } = new();
}
