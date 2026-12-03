namespace DeadCellsMultiplayerX.Contracts.Snapshots;

using MessagePack;

/// <summary>The current native pose plus recent clip starts between network frames.</summary>
[MessagePackObject]
public sealed class AnimationSnapshot
{
    internal const int MaxChanges = 8;

    [Key(0)] public AnimationSample Current { get; set; } = null!;
    [Key(1)] public List<AnimationSample>? Changes { get; set; }

    internal AnimationSnapshot CurrentOnly()
        => this.Changes == null ? this : new AnimationSnapshot { Current = this.Current };
}
