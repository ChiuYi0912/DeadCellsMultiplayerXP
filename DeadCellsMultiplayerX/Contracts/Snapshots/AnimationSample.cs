namespace DeadCellsMultiplayerX.Contracts.Snapshots;

using MessagePack;

/// <summary>Phase and playback options of a native animation instance.</summary>
[MessagePackObject]
public sealed class AnimationSample
{
    [Key(0)] public long PlaybackId { get; set; }
    [Key(1)] public long SampleTimeMs { get; set; }
    [Key(2)] public string GroupName { get; set; } = string.Empty;
    [Key(3)] public int Cursor { get; set; }
    [Key(4)] public double FrameProgress { get; set; }
    [Key(5)] public int Frame { get; set; }
    [Key(6)] public double Speed { get; set; }
    [Key(7)] public int Plays { get; set; }
    [Key(8)] public double PlayDuration { get; set; } = -1;
    [Key(9)] public AnimationClipOptions Options { get; set; }
    [Key(10)] public int StopFrame { get; set; } = -1;
    [Key(11)] public int SequenceStart { get; set; } = -1;
    [Key(12)] public int SequenceEnd { get; set; } = -1;
}
