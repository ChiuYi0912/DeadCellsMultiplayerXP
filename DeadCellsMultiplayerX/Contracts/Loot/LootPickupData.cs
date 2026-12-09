namespace DeadCellsMultiplayerX.Contracts.Loot;

using MessagePack;

[MessagePackObject]
public sealed class LootPickedUpData
{
    [Key(0)] public uint NetId { get; set; }
    [Key(1)] public int Gold { get; set; }
    [Key(2)] public int Cells { get; set; }
    [Key(5)] public int ComboGold { get; set; }
    [Key(6)] public string? KeyId { get; set; }
    [Key(7)] public int KeyDelta { get; set; }
}
