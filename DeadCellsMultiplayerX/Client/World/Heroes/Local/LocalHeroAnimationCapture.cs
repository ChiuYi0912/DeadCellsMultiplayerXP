namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

using dc.libs.heaps.slib;
using dc.libs.heaps.slib._AnimManager;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;

/// <summary>Samples native sprite playback and retains recent transitions for frame upload.</summary>
internal sealed class LocalHeroAnimationCapture
{
    private const long CHANGE_RETENTION_MS = 300;

    private readonly List<AnimInfo> changes = [];
    private HSprite? sprite;
    private LevelKey level;
    private nint managerPointer;
    private nint instancePointer;
    private string group = string.Empty;
    private long playbackId;
    private long startedAt;
    private int sequenceStart = -1;
    private int sequenceEnd = -1;

    public bool Tracks(AnimManager manager) => this.managerPointer == manager.HashlinkPointer;

    public AnimInfo Capture(HSprite sprite, LevelKey level, long nowMs)
    {
        var manager = sprite.get_anim();
        if (this.level != level || this.managerPointer != manager.HashlinkPointer)
        {
            this.Reset();
            this.sprite = sprite;
            this.level = level;
            this.managerPointer = manager.HashlinkPointer;
        }

        return this.Read(sprite, manager, nowMs, captureSnapshot: true)!;
    }

    public void Observe(AnimManager manager, long nowMs)
    {
        if (this.managerPointer == manager.HashlinkPointer && this.sprite != null)
        {
            this.Read(this.sprite, manager, nowMs, captureSnapshot: false);
        }
    }

    public List<AnimInfo>? CopyRecentChanges(long nowMs)
    {
        while (this.changes.Count > 0 && nowMs - this.changes[0].StartTime > CHANGE_RETENTION_MS)
        {
            this.changes.RemoveAt(0);
        }

        return this.changes.Count == 0 ? null : [.. this.changes];
    }

    public void Reset()
    {
        this.sprite = null;
        this.level = default;
        this.managerPointer = 0;
        this.instancePointer = 0;
        this.group = string.Empty;
        this.changes.Clear();
    }

    private AnimInfo? Read(HSprite sprite, AnimManager manager, long nowMs, bool captureSnapshot)
    {
        var stack = manager.stack;
        var current = stack != null && stack.length > 0 ? stack.getDyn(0) as AnimInstance : null;
        var pointer = current?.HashlinkPointer ?? 0;
        if (!captureSnapshot && pointer != 0 && pointer == this.instancePointer)
        {
            return null;
        }

        var group = (current?.group ?? sprite.groupName)?.ToString() ?? string.Empty;
        var changed = pointer != this.instancePointer || group != this.group;
        if (changed)
        {
            this.instancePointer = pointer;
            this.group = group;
            this.playbackId++;
            this.startedAt = Math.Max(nowMs, this.startedAt);
            (this.sequenceStart, this.sequenceEnd) = GetCustomSequence(sprite, current);
        }
        else if (!captureSnapshot)
        {
            return null;
        }

        var flags = current == null ? AnimationClipOptions.HoldPose : AnimationClipOptions.None;
        if (current?.reverse == true)
        {
            flags |= AnimationClipOptions.Reverse;
        }
        if (current?.pauseOnLastFrame == true)
        {
            flags |= AnimationClipOptions.PauseOnLastFrame;
        }
        if (current?.stopOnLastFrame == true)
        {
            flags |= AnimationClipOptions.StopOnLastFrame;
        }

        var cursor = current?.animCursor ?? 0;
        var frameProgress = current?.curFrameCpt ?? 0;
        if (current != null && current.paused && current.pauseOnLastFrame && current.plays <= 0)
        {
            // The native update wraps the cursor before pausing on the displayed end frame.
            cursor = Math.Max(0, current.frames.length - 1);
            frameProgress = 0;
        }

        var sample = new AnimInfo
        {
            GroupName = group,
            StartTime = this.startedAt,
            Frame = sprite.frame,
            AnimCursor = cursor,
            Speed = (current?.speed ?? 1) * manager.genSpeed,
            Plays = Math.Max(current?.plays ?? 0, 0),
            Paused = current?.paused ?? true,
            PlayDuration = current?.playDuration ?? -1,
            Playback = new AnimationPlaybackState
            {
                Id = this.playbackId,
                SampleTimeMs = Math.Max(nowMs, this.startedAt),
                FrameProgress = frameProgress,
                StopFrame = current?.stopFrame ?? -1,
                Options = flags,
                SequenceStart = this.sequenceStart,
                SequenceEnd = this.sequenceEnd,
            },
        };

        if (changed)
        {
            if (this.changes.Count == HeroDynamic.MaxAnimationChanges)
            {
                this.changes.RemoveAt(0);
            }
            this.changes.Add(sample);
        }

        return sample;
    }

    private static (int Start, int End) GetCustomSequence(HSprite sprite, AnimInstance? current)
    {
        if (current == null || current.frames.length == 0
            || sprite.lib.groups.get(current.group) is not LibGroup group
            || current.frames.HashlinkPointer == group.anim?.HashlinkPointer)
        {
            return (-1, -1);
        }

        var frames = current.frames;
        if (frames.getDyn(0) is int start && frames.getDyn(frames.length - 1) is int end
            && start >= 0 && end >= start && end - start == frames.length - 1)
        {
            return (start, end);
        }

        return (-1, -1);
    }
}
