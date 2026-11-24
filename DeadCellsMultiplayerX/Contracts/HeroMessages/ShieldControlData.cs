namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using DeadCellsMultiplayerX.Contracts.Actions;
using MessagePack;

[MessagePackObject]
public sealed class ShieldControlData
{
    [Key(0)] public int Slot { get; set; }
    [Key(1)] public int ItemPermanentId { get; set; }
    [Key(2)] public ShieldIntentKind Phase { get; set; }
}
