namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Animation;

using DeadCellsMultiplayerX.Contracts.Snapshots;

internal static class AnimationTimeline
{
    public static AnimationSample? Select(AnimationSnapshot? previous, AnimationSnapshot? next, double renderTimeMs)
    {
        AnimationSample? selected = null;
        SelectFrom(previous, renderTimeMs, ref selected);
        if (!ReferenceEquals(previous, next))
        {
            SelectFrom(next, renderTimeMs, ref selected);
        }

        return selected;
    }

    private static void SelectFrom(AnimationSnapshot? state, double renderTimeMs, ref AnimationSample? selected)
    {
        if (state == null)
        {
            return;
        }

        var changes = state.Changes;
        if (changes != null)
        {
            var changesCountAtMostMaxChanges = changes.Count <= AnimationSnapshot.MaxChanges;
            if (changesCountAtMostMaxChanges)
            {
                foreach (var change in changes)
                {
                    SelectSample(change, renderTimeMs, ref selected);
                }
            }
        }
        SelectSample(state.Current, renderTimeMs, ref selected);
    }

    private static void SelectSample(AnimationSample? sample, double renderTimeMs, ref AnimationSample? selected)
    {
        if (sample == null)
        {
            return;
        }

        var playbackIdIsNonpositiveOrNotFrameProgressIsFinite = sample.PlaybackId <= 0 || sample.SampleTimeMs <= 0
            || sample.SampleTimeMs > renderTimeMs || string.IsNullOrEmpty(sample.GroupName)
            || sample.GroupName.Length > 128 || !double.IsFinite(sample.Speed) || !double.IsFinite(sample.FrameProgress);
        if (playbackIdIsNonpositiveOrNotFrameProgressIsFinite)
        {
            return;
        }

        var selectedIsMissingOrSample = selected == null || sample.SampleTimeMs > selected.SampleTimeMs
            || (sample.SampleTimeMs == selected.SampleTimeMs && sample.PlaybackId >= selected.PlaybackId);
        if (selectedIsMissingOrSample)
        {
            selected = sample;
        }
    }
}
