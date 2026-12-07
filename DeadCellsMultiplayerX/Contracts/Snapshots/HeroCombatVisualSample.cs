namespace DeadCellsMultiplayerX.Contracts.Snapshots;

using MessagePack;

/// <summary>A sprite sampled from a weapon entity on the controlling client.</summary>
[MessagePackObject]
public sealed record HeroCombatVisualSample(
    [property: Key(0)] uint LocalId,
    [property: Key(1)] string Atlas,
    [property: Key(2)] string Group,
    [property: Key(3)] int Frame,
    [property: Key(4)] int Layer,
    [property: Key(5)] HeroCombatVisualState State,
    [property: Key(6)] AnimationSnapshot? Animation,
    [property: Key(7)] uint ParentLocalId = 0)
{
    internal const int MaxPerHero = 64;

    internal static bool IsValidSprite(string? atlas, string? group, int frame, int layer)
        => atlas is { Length: > 0 and <= 256 } && group is { Length: > 0 and <= 128 }
            && frame is >= 0 and <= 4096 && layer is >= 0 and <= 256;

    internal bool IsValid() => this.LocalId != 0 && this.ParentLocalId != this.LocalId
        && IsValidSprite(this.Atlas, this.Group, this.Frame, this.Layer)
        && this.State?.IsValid() == true;

    internal AnimationSnapshot? ValidAnimation(long capturedTime)
    {
        bool IsValidSample(AnimationSample? sample) => sample != null && sample.PlaybackId > 0
            && sample.SampleTimeMs >= capturedTime - 1000 && sample.SampleTimeMs <= capturedTime + 200
            && sample.GroupName is { Length: > 0 and <= 128 }
            && double.IsFinite(sample.FrameProgress) && double.IsFinite(sample.Speed);

        var animation = this.Animation;
        if (animation == null || !IsValidSample(animation.Current))
        {
            return null;
        }

        var changes = animation.Changes;
        return changes != null
            && (changes.Count > AnimationSnapshot.MaxChanges || !changes.TrueForAll(IsValidSample))
            ? animation.CurrentOnly() : animation;
    }
}
