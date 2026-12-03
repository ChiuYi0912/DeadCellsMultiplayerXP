namespace DeadCellsMultiplayerX.Contracts.Snapshots;

using MessagePack;

/// <summary>Extra playback state carried by hero snapshots.</summary>
[MessagePackObject]
public sealed class AnimationPlaybackState
{
    [Key(0)] public long Id { get; set; }
    [Key(1)] public long SampleTimeMs { get; set; }
    [Key(2)] public double FrameProgress { get; set; }
    [Key(3)] public AnimationClipOptions Options { get; set; }
    [Key(4)] public int StopFrame { get; set; } = -1;
    [Key(5)] public int SequenceStart { get; set; } = -1;
    [Key(6)] public int SequenceEnd { get; set; } = -1;
}
