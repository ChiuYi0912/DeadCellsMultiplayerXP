namespace DeadCellsMultiplayerX.Contracts.Entities;

using MessagePack;

[MessagePackObject]
public sealed class HeroCombatVisualSpawn
{
    [Key(0)] public string OwnerGuid { get; set; } = string.Empty;
    [Key(1)] public string Atlas { get; set; } = string.Empty;
    [Key(2)] public string Group { get; set; } = string.Empty;
    [Key(3)] public int Frame { get; set; }
    [Key(4)] public int Layer { get; set; }
    [Key(5)] public uint ParentNetId { get; set; }
}
