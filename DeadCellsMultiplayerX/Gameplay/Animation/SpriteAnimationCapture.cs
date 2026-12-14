namespace DeadCellsMultiplayerX.Gameplay.Animation;

using dc.libs.heaps.slib;
using dc.libs.heaps.slib._AnimManager;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;

/// <summary>Samples native sprite playback and retains recent clip starts for the network frame.</summary>
internal sealed class SpriteAnimationCapture(HSprite sprite)
{
    private const long CHANGE_RETENTION_MS = 300;

    private readonly List<AnimationSample> changes = [];
    private LevelKey level;
    private nint instancePointer;
    private string group = string.Empty;
    private long playbackId;
    private long lastSampleTime;
    private int sequenceStart = -1;
    private int sequenceEnd = -1;

    public AnimationSnapshot Capture(AnimManager manager, LevelKey level, long nowMs, ref long lastPlaybackId)
    {
        var levelDiffersFromExpectedLevel = this.level != level;
        if (levelDiffersFromExpectedLevel)
        {
            this.level = level;
            this.instancePointer = 0;
            this.group = string.Empty;
            this.changes.Clear();
        }

        var current = this.Read(manager, nowMs, captureSnapshot: true, ref lastPlaybackId)!;
        while (this.changes.Count > 0 && current.SampleTimeMs - this.changes[0].SampleTimeMs > CHANGE_RETENTION_MS)
        {
            this.changes.RemoveAt(0);
        }

        return new AnimationSnapshot
        {
            Current = current,
            Changes = this.changes.Count == 0 ? null : [.. this.changes],
        };
    }

    public void Observe(AnimManager manager, long nowMs, ref long lastPlaybackId)
        => this.Read(manager, nowMs, captureSnapshot: false, ref lastPlaybackId);

    private AnimationSample? Read(AnimManager manager, long nowMs, bool captureSnapshot, ref long lastPlaybackId)
    {
        var stack = manager.stack;
        var current = stack != null && stack.length > 0 ? stack.getDyn(0) as AnimInstance : null;
        var pointer = current?.HashlinkPointer ?? 0;
        var canSkipUnchangedAnimation = !captureSnapshot && pointer != 0 && pointer == this.instancePointer;
        if (canSkipUnchangedAnimation)
        {
            return null;
        }

        var group = (current?.group ?? sprite.groupName)?.ToString() ?? string.Empty;
        var changed = this.playbackId == 0 || pointer != this.instancePointer || group != this.group;
        if (changed)
        {
            this.instancePointer = pointer;
            this.group = group;
            this.playbackId = ++lastPlaybackId;
            (this.sequenceStart, this.sequenceEnd) = GetCustomSequence(sprite, current);
        }
        else if (!captureSnapshot)
        {
            return null;
        }

        var flags = current == null ? AnimationClipOptions.HoldPose : AnimationClipOptions.None;
        var isCurrentReverse = current?.reverse == true;
        if (isCurrentReverse)
        {
            flags |= AnimationClipOptions.Reverse;
        }
        var isCurrentPauseOnLastFrame = current?.pauseOnLastFrame == true;
        if (isCurrentPauseOnLastFrame)
        {
            flags |= AnimationClipOptions.PauseOnLastFrame;
        }
        var isCurrentStopOnLastFrame = current?.stopOnLastFrame == true;
        if (isCurrentStopOnLastFrame)
        {
            flags |= AnimationClipOptions.StopOnLastFrame;
        }
        var currentIsMissingOrPaused = current == null || current.paused;
        if (currentIsMissingOrPaused)
        {
            flags |= AnimationClipOptions.Paused;
        }

        var cursor = current?.animCursor ?? 0;
        var frameProgress = current?.curFrameCpt ?? 0;
        if (current != null)
        {
            var pausedAndPlaysIsNonpositive = current.paused && current.pauseOnLastFrame && current.plays <= 0;
            if (pausedAndPlaysIsNonpositive)
            {
                // The native update wraps the cursor before pausing on the displayed end frame.
                cursor = Math.Max(0, current.frames.length - 1);
                frameProgress = 0;
            }
        }

        this.lastSampleTime = Math.Max(nowMs, this.lastSampleTime);
        var sample = new AnimationSample
        {
            PlaybackId = this.playbackId,
            SampleTimeMs = this.lastSampleTime,
            GroupName = group,
            Frame = sprite.frame,
            Cursor = cursor,
            FrameProgress = frameProgress,
            Speed = (current?.speed ?? 1) * manager.genSpeed,
            Plays = Math.Max(current?.plays ?? 0, 0),
            PlayDuration = current?.playDuration ?? -1,
            StopFrame = current?.stopFrame ?? -1,
            Options = flags,
            SequenceStart = this.sequenceStart,
            SequenceEnd = this.sequenceEnd,
        };

        if (changed)
        {
            var changesCountMatchesMaxChanges = this.changes.Count == AnimationSnapshot.MaxChanges;
            if (changesCountMatchesMaxChanges)
            {
                this.changes.RemoveAt(0);
            }
            this.changes.Add(sample);
        }

        return sample;
    }

    private static (int Start, int End) GetCustomSequence(HSprite sprite, AnimInstance? current)
    {
        if (current == null)
        {
            return (-1, -1);
        }

        var usesNativeAnimationFrames = current.frames.length == 0
            || sprite.lib.groups.get(current.group) is not LibGroup group
            || current.frames.HashlinkPointer == group.anim?.HashlinkPointer;
        if (usesNativeAnimationFrames)
        {
            return (-1, -1);
        }

        var frames = current.frames;
        if (frames.getDyn(0) is int start && frames.getDyn(frames.length - 1) is int end)
        {
            var hasContiguousFrameIndices = start >= 0 && end >= start && end - start == frames.length - 1;
            if (hasContiguousFrameIndices)
            {
                return (start, end);
            }
        }

        return (-1, -1);
    }
}
