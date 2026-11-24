namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using MessagePack;

[MessagePackObject]
public sealed class HeroExecutionState
{
    [Key(0)] public int CX { get; set; }
    [Key(1)] public int CY { get; set; }
    [Key(2)] public double XR { get; set; }
    [Key(3)] public double YR { get; set; }
    [Key(4)] public int Dir { get; set; }
    [Key(5)] public double DX { get; set; }
    [Key(6)] public double DY { get; set; }
    [Key(7)] public int BrutalityTier { get; set; }
    [Key(8)] public int SurvivalTier { get; set; }
    [Key(9)] public int TacticTier { get; set; }
}
