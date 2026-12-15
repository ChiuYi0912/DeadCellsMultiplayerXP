namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Animation;

using dc.hl.types;
using dc.libs.heaps.slib._AnimManager;
using dc.libs.heaps.slib;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using ModCore.Utilities;

/// <summary>Replays a replicated timeline on a single native sprite.</summary>
internal sealed class SpriteAnimationPlayer
{
    private const double MAX_EXTRAPOLATION_SECONDS = 0.1;
    private const double SEEK_THRESHOLD_FRAMES = 3;
    private const double MAX_SPEED_CORRECTION = 0.1;

    private (AnimManager Animator, ArrayObj StateAnims, ArrayObj Transitions, double GlobalSpeed)? binding;
    private long playbackId;
    private long lastSampleTime = -1;

    public void SyncAnimation(
        HSprite? sprite, AnimationSnapshot? previous, AnimationSnapshot? next, double renderTimeSec)
    {
        var renderTimeMs = renderTimeSec * 1000;
        var sample = AnimationTimeline.Select(previous, next, renderTimeMs);
        if (sample == null || sprite == null)
        {
            return;
        }

        var anim = sprite.get_anim();
        if (anim == null || anim.destroyed)
        {
            return;
        }

        var bindingAnimatorDiffersFromHashlinkPointer = this.binding?.Animator.HashlinkPointer != anim.HashlinkPointer;
        if (bindingAnimatorDiffersFromHashlinkPointer)
        {
            this.Reset();
            var getDoesNotMatch = sprite.lib.groups.get(sample.GroupName.AsHaxeString()) is not LibGroup;
            if (getDoesNotMatch)
            {
                return;
            }

            // The source timeline already includes the native transition clips and global speed.
            this.binding = (anim, anim.stateAnims, anim.transitions, anim.genSpeed);
            anim.removeAllStateAnims();
            anim.transitions = (ArrayObj)ArrayUtils.CreateDyn().array;
            anim.genSpeed = 1;
        }

        var sampleTimeMsBelowLastSampleTimeOrSample = sample.SampleTimeMs < this.lastSampleTime
            || (sample.SampleTimeMs == this.lastSampleTime && sample.PlaybackId <= this.playbackId);
        if (sampleTimeMsBelowLastSampleTimeOrSample)
        {
            return;
        }

        var changed = sample.PlaybackId != this.playbackId;
        this.playbackId = sample.PlaybackId;
        this.lastSampleTime = sample.SampleTimeMs;

        var holdPose = sample.Options.HasFlag(AnimationClipOptions.HoldPose);
        var active = anim.stack.length > 0 ? anim.stack.getDyn(0) as AnimInstance : null;
        var replacedLocally = active != null && active.group?.ToString() != sample.GroupName;
        var restart = changed || replacedLocally
            || (holdPose && (sprite.frame != sample.Frame || sprite.groupName?.ToString() != sample.GroupName));
        var restartAndNotStartClip = restart && !StartClip(sprite, anim, sample);
        if (restartAndNotStartClip)
        {
            return;
        }

        if (!holdPose && anim.stack.length > 0 && anim.stack.getDyn(0) is AnimInstance instance)
        {
            var groupToStringMatchesGroupName = instance.group?.ToString() == sample.GroupName;
            if (groupToStringMatchesGroupName)
            {
                AlignClip(anim, instance, sample, renderTimeMs, restart);
            }
        }
    }

    public void Reset()
    {
        var previous = this.binding;
        this.binding = null;
        this.playbackId = 0;
        this.lastSampleTime = -1;

        if (previous.HasValue && !previous.Value.Animator.destroyed)
        {
            var (animator, stateAnims, transitions, globalSpeed) = previous.Value;
            animator.stateAnims = stateAnims;
            animator.transitions = transitions;
            animator.genSpeed = globalSpeed;
        }
    }

    private static bool StartClip(HSprite sprite, AnimManager anim, AnimationSample sample)
    {
        var group = sample.GroupName.AsHaxeString();
        if (sprite.lib.groups.get(group) is not LibGroup clip)
        {
            return false;
        }

        if (sample.Options.HasFlag(AnimationClipOptions.HoldPose))
        {
            var frameIsNonnegativeAndFrameIsInBounds = sample.Frame >= 0 && sample.Frame < clip.frames.length;
            if (frameIsNonnegativeAndFrameIsInBounds)
            {
                anim.stopWithoutStateAnims(group, sample.Frame);
            }
            return false;
        }

        var sequenceStartIsNonnegative = sample.SequenceStart >= 0;
        if (sequenceStartIsNonnegative)
        {
            var cannotStartClip = sample.SequenceEnd < sample.SequenceStart || sample.SequenceEnd >= clip.frames.length;
            if (cannotStartClip)
            {
                return false;
            }

            anim.playCustomSequence(group, sample.SequenceStart, sample.SequenceEnd, false);
            return true;
        }

        var animIsMissingOrLengthIsZero = clip.anim == null || clip.anim.length == 0;
        if (animIsMissingOrLengthIsZero)
        {
            return false;
        }

        anim.play(group, Math.Clamp(sample.Plays, 1, 999999), false);
        return true;
    }

    private static void AlignClip(
        AnimManager anim, AnimInstance instance, AnimationSample sample, double renderTimeMs, bool changed)
    {
        var length = instance.frames.length;
        var lengthIsNonpositive = length <= 0;
        if (lengthIsNonpositive)
        {
            return;
        }

        var paused = sample.Options.HasFlag(AnimationClipOptions.Paused);
        var speed = Math.Clamp(sample.Speed, 0, 16);
        var fps = Math.Clamp(dc.hxd.Timer.Class.wantedFPS, 1, 240);
        var ageTicks = paused ? 0
            : Math.Clamp((renderTimeMs - sample.SampleTimeMs) / 1000, 0, MAX_EXTRAPOLATION_SECONDS) * fps;
        var loops = sample.Plays > 1 && sample.StopFrame < 0;
        var phase = Math.Clamp(sample.Cursor, 0, length - 1)
            + Math.Clamp(sample.FrameProgress, 0, 1) + (ageTicks * speed);
        var target = loops ? phase % length : Math.Min(phase, length - 1);
        var difference = target - (instance.animCursor + instance.curFrameCpt);
        if (loops)
        {
            difference = Math.IEEERemainder(difference, length);
        }

        var reverse = sample.Options.HasFlag(AnimationClipOptions.Reverse);
        var changedOrAbsAtLeastSeekThresholdFrames = changed || paused != instance.paused || reverse != instance.reverse
            || Math.Abs(difference) >= SEEK_THRESHOLD_FRAMES;
        if (changedOrAbsAtLeastSeekThresholdFrames)
        {
            instance.reverse = reverse;
            var cursor = (int)target;
            anim.setFrame(cursor);
            instance.curFrameCpt = target - cursor;
            instance.plays = Math.Clamp(sample.Plays, 1, 999999);
            instance.playDuration = double.IsFinite(sample.PlayDuration) && sample.PlayDuration > 0
                ? Math.Max(1, Math.Min(sample.PlayDuration - ageTicks, 3600))
                : -1;
            difference = 0;
        }

        instance.stopFrame = Math.Clamp(sample.StopFrame, -1, length - 1);
        instance.stopOnLastFrame = sample.Options.HasFlag(AnimationClipOptions.StopOnLastFrame);
        instance.pauseOnLastFrame = sample.Options.HasFlag(AnimationClipOptions.PauseOnLastFrame);
        instance.paused = paused;
        instance.speed = speed * (1 + Math.Clamp(difference * 0.05, -MAX_SPEED_CORRECTION, MAX_SPEED_CORRECTION));
    }
}
