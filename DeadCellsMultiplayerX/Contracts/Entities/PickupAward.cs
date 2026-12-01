namespace DeadCellsMultiplayerX.Contracts.Entities;

using MessagePack;

[MessagePackObject]
public sealed class PickupAward<TReward> where TReward : class
{
    [Key(0)] public long Id { get; set; }
    [Key(1)] public string WinnerGuid { get; set; } = string.Empty;
    [Key(2)] public TReward Reward { get; set; } = null!;
}
