namespace DeadCellsMultiplayerX.Client.World.Heroes.Remote;

using dc.libs.heaps.slib;
using dc.libs.heaps.slib._AnimManager;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Utilities;
using ModCore.Utilities;

/// <summary>Plays the source hero's animation timeline with the native sprite animator.</summary>
internal sealed class RemoteHeroAnimation(RemoteHero owner)
{
    private const double MAX_EXTRAPOLATION_SECONDS = 0.1;
    private const double SEEK_THRESHOLD_FRAMES = 3;
    private const double MAX_SPEED_CORRECTION = 0.1;

    private nint managerPointer;
    private long playbackId;
    private long lastSampleTime = -1;
    private string legacyGroup = string.Empty;
    private long legacyStart = -1;

    public void SyncAnimation(HeroDynamic previous, HeroDynamic next, double renderTimeSec)
    {
        var sprite = owner.spr;
        var anim = sprite?.get_anim();
        if (!owner.IsActive || sprite == null || anim == null || anim.destroyed)
        {
            return;
        }

        if (this.managerPointer != anim.HashlinkPointer)
        {
            this.OnSpriteChanged();
            this.managerPointer = anim.HashlinkPointer;
            anim.removeAllStateAnims();
            anim.transitions.resize(0);
            anim.genSpeed = 1;
        }

        var renderTimeMs = renderTimeSec * 1000;
        var sample = HeroAnimationTimeline.Select(previous, next, renderTimeMs);
        var playback = sample?.Playback;
        if (sample == null || playback == null)
        {
            if (this.playbackId == 0 && previous.Anim?.Playback == null && next.Anim?.Playback == null)
            {
                var legacy = AnimStateApplier.Select(previous.Anim, next.Anim, renderTimeSec);
                if (legacy != null && AnimStateApplier.Play(anim, legacy, this.legacyGroup, this.legacyStart))
                {
                    this.legacyGroup = legacy.GroupName;
                    this.legacyStart = legacy.StartTime;
                }
            }
            return;
        }

        if (playback.Id < this.playbackId
            || (playback.Id == this.playbackId && playback.SampleTimeMs <= this.lastSampleTime))
        {
            return;
        }

        var changed = playback.Id != this.playbackId;
        this.playbackId = playback.Id;
        this.lastSampleTime = playback.SampleTimeMs;
        var holdPose = playback.Options.HasFlag(AnimationClipOptions.HoldPose);
        if ((changed || (holdPose && sprite.frame != sample.Frame))
            && !StartClip(sprite, anim, sample, playback))
        {
            return;
        }

        if (!holdPose && anim.stack.length > 0 && anim.stack.getDyn(0) is AnimInstance instance
            && instance.group?.ToString() == sample.GroupName)
        {
            AlignClip(anim, instance, sample, playback, renderTimeMs, changed);
        }
    }

    public void OnSpriteChanged()
    {
        this.managerPointer = 0;
        this.playbackId = 0;
        this.lastSampleTime = -1;
        this.legacyGroup = string.Empty;
        this.legacyStart = -1;
    }

    private static bool StartClip(HSprite sprite, AnimManager anim, AnimInfo sample, AnimationPlaybackState playback)
    {
        var group = sample.GroupName.AsHaxeString();
        if (sprite.lib.groups.get(group) is not LibGroup clip)
        {
            return false;
        }

        if (playback.Options.HasFlag(AnimationClipOptions.HoldPose))
        {
            if (sample.Frame >= 0 && sample.Frame < clip.frames.length)
            {
                anim.stopWithoutStateAnims(group, sample.Frame);
            }
            return false;
        }

        if (playback.SequenceStart >= 0)
        {
            if (playback.SequenceEnd < playback.SequenceStart || playback.SequenceEnd >= clip.frames.length)
            {
                return false;
            }

            _ = anim.playCustomSequence(group, playback.SequenceStart, playback.SequenceEnd, false);
            return true;
        }

        if (clip.anim == null || clip.anim.length == 0)
        {
            return false;
        }

        _ = anim.play(group, Math.Clamp(sample.Plays, 1, 999999), false);
        return true;
    }

    private static void AlignClip(
        AnimManager anim, AnimInstance instance, AnimInfo sample, AnimationPlaybackState playback,
        double renderTimeMs, bool changed)
    {
        var length = instance.frames.length;
        if (length <= 0)
        {
            return;
        }

        var speed = Math.Clamp(sample.Speed, 0, 16);
        var fps = Math.Clamp(dc.hxd.Timer.Class.wantedFPS, 1, 240);
        var ageTicks = sample.Paused ? 0
            : Math.Clamp((renderTimeMs - playback.SampleTimeMs) / 1000, 0, MAX_EXTRAPOLATION_SECONDS) * fps;
        var loops = sample.Plays > 1 && playback.StopFrame < 0;
        var phase = Math.Clamp(sample.AnimCursor, 0, length - 1)
            + Math.Clamp(playback.FrameProgress, 0, 1) + (ageTicks * speed);
        var target = loops ? phase % length : Math.Min(phase, length - 1);
        var difference = target - (instance.animCursor + instance.curFrameCpt);
        if (loops)
        {
            difference = Math.IEEERemainder(difference, length);
        }

        var reverse = playback.Options.HasFlag(AnimationClipOptions.Reverse);
        if (changed || sample.Paused != instance.paused || reverse != instance.reverse
            || Math.Abs(difference) >= SEEK_THRESHOLD_FRAMES)
        {
            instance.reverse = reverse;
            var cursor = (int)target;
            _ = anim.setFrame(cursor);
            instance.curFrameCpt = target - cursor;
            instance.plays = Math.Clamp(sample.Plays, 1, 999999);
            instance.playDuration = double.IsFinite(sample.PlayDuration) && sample.PlayDuration > 0
                ? Math.Max(1, Math.Min(sample.PlayDuration - ageTicks, 3600))
                : -1;
            difference = 0;
        }

        instance.stopFrame = Math.Clamp(playback.StopFrame, -1, length - 1);
        instance.stopOnLastFrame = playback.Options.HasFlag(AnimationClipOptions.StopOnLastFrame);
        instance.pauseOnLastFrame = playback.Options.HasFlag(AnimationClipOptions.PauseOnLastFrame);
        instance.paused = sample.Paused;
        instance.speed = speed * (1 + Math.Clamp(difference * 0.05, -MAX_SPEED_CORRECTION, MAX_SPEED_CORRECTION));
    }
}
