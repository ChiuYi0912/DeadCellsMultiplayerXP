namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

using DeadCellsMultiplayerX.Contracts.Actions;
using MessagePack;

[MessagePackObject]
public sealed class ShieldBlockData
{
    [Key(0)] public int Slot { get; set; }
    [Key(1)] public ShieldBlockKind BlockKind { get; set; }
    [Key(2)] public bool Held { get; set; }
    [Key(3)] public bool Countered { get; set; }
    [Key(4)] public uint SourceNetId { get; set; }
    [Key(5)] public long StunDurationMs { get; set; }
    [Key(6)] public bool SkillInterrupted { get; set; }
    [Key(7)] public long ParryWindowEndMs { get; set; }
}
