namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using MessagePack;

[MessagePackObject]
public sealed class SkillUseData
{
    [Key(0)] public int Slot { get; set; }
    [Key(1)] public int ItemPermanentId { get; set; }
}
