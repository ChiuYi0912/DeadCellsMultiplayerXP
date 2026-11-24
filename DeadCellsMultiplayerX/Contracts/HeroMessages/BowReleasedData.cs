namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using DeadCellsMultiplayerX.Contracts.Actions;
using MessagePack;

[MessagePackObject]
public sealed class BowReleasedData
{
    [Key(0)] public int Slot { get; set; }
    [Key(1)] public ItemRef Item { get; set; } = new();
    [Key(2)] public HeroExecutionState State { get; set; } = new();
    [Key(3)] public int Cycle { get; set; }
    [Key(4)] public double ChargeFrames { get; set; }
}
