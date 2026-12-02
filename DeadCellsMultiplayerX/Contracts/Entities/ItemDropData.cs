namespace DeadCellsMultiplayerX.Contracts.Entities;

using DeadCellsMultiplayerX.Contracts.Actions;
using MessagePack;

[MessagePackObject]
public sealed class ItemDropSpawnData
{
    [Key(0)] public int Cx { get; set; }
    [Key(1)] public int Cy { get; set; }
    [Key(2)] public ItemRef Item { get; set; } = new();
    [Key(3)] public bool? LongPressPickup { get; set; }
}

[MessagePackObject]
public sealed class ItemDropPickupData
{
    [Key(0)] public uint NetId { get; set; }
    [Key(1)] public bool LongPress { get; set; }
    [Key(2)] public int Slot { get; set; } = -1;
    /// <summary>The item shown in the selected slot at confirmation, or null for a vacant slot.</summary>
    [Key(3)] public int? ExpectedSlotItemId { get; set; }
}

[MessagePackObject]
public sealed class ItemDropPickedUpData
{
    [Key(0)] public ItemRef Item { get; set; } = new();
    [Key(1)] public int Slot { get; set; }
    [Key(2)] public uint NetId { get; set; }
}
