namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using MessagePack;

[MessagePackObject]
public sealed class BowReleaseData
{
    [Key(0)] public int Slot { get; set; }
    [Key(1)] public int ItemPermanentId { get; set; }
    [Key(2)] public int Cycle { get; set; }
    [Key(3)] public double ChargeFrames { get; set; }
}
