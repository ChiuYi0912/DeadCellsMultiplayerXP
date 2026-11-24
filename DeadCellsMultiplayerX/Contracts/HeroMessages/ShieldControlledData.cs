namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using DeadCellsMultiplayerX.Contracts.Actions;
using MessagePack;

[MessagePackObject]
public sealed class ShieldControlledData
{
    [Key(0)] public int Slot { get; set; }
    [Key(1)] public ShieldIntentKind Phase { get; set; }
}
