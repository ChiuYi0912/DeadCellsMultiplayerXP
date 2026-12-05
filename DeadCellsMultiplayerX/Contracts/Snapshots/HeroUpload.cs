namespace DeadCellsMultiplayerX.Contracts.Snapshots;

using MessagePack;

/// <summary>
/// 客户端每帧上传给服务端的统一包
/// </summary>
[MessagePackObject]
public class HeroUpload
{
    [Key(0)] public long ClientTime { get; set; }
    [Key(1)] public uint FrameId { get; set; }
    [Key(2)] public HeroSpawn? Spawn { get; set; }
    [Key(3)] public HeroDynamic Dynamic { get; set; } = null!;
    [Key(4)] public List<HeroVisualEffectSample>? VisualEffects { get; set; }
    [Key(5)] public List<HeroCombatVisualSample>? CombatVisuals { get; set; }
}
