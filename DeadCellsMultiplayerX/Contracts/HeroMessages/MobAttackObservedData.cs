namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using MessagePack;

[MessagePackObject]
public sealed class MobAttackObservedData
{
    [Key(0)] public MobAttackResultKind Result { get; set; }
    [Key(1)] public uint MobNetId { get; set; }
    [Key(2)] public long MobActionId { get; set; }
    [Key(3)] public int HitIndex { get; set; }
}
