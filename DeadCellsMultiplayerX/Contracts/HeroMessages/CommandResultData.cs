namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using DeadCellsMultiplayerX.Contracts.Actions;
using MessagePack;

[MessagePackObject]
public sealed class CommandResultData
{
    [Key(0)] public bool Accepted { get; set; }
    [Key(1)] public HeroRejection Rejection { get; set; }
}
