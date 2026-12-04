namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using MessagePack;

[MessagePackObject]
public sealed class MobAttackResultData
{
    [Key(0)] public uint MobNetId { get; set; }
    [Key(1)] public long MobActionId { get; set; }
    [Key(2)] public int HitIndex { get; set; }
    [Key(3)] public MobAttackResultKind Result { get; set; }
    [Key(4)] public bool SkillInterrupted { get; set; }
}
