namespace DeadCellsMultiplayerX.Client.World.Heroes.Remote;

using DeadCellsMultiplayerX.Contracts.Snapshots;

internal static class HeroAnimationTimeline
{
    public static AnimInfo? Select(HeroDynamic previous, HeroDynamic next, double renderTimeMs)
    {
        AnimInfo? selected = null;
        SelectFrom(previous, renderTimeMs, ref selected);
        if (!ReferenceEquals(previous, next))
        {
            SelectFrom(next, renderTimeMs, ref selected);
        }

        return selected;
    }

    private static void SelectFrom(HeroDynamic state, double renderTimeMs, ref AnimInfo? selected)
    {
        var changes = state.AnimationChanges;
        if (changes != null && changes.Count <= HeroDynamic.MaxAnimationChanges)
        {
            foreach (var change in changes)
            {
                SelectSample(change, renderTimeMs, ref selected);
            }
        }
        SelectSample(state.Anim, renderTimeMs, ref selected);
    }

    private static void SelectSample(AnimInfo? sample, double renderTimeMs, ref AnimInfo? selected)
    {
        var playback = sample?.Playback;
        if (sample == null || playback == null || playback.Id <= 0 || playback.SampleTimeMs <= 0
            || playback.SampleTimeMs > renderTimeMs || string.IsNullOrEmpty(sample.GroupName)
            || sample.GroupName.Length > 128 || !double.IsFinite(sample.Speed) || !double.IsFinite(playback.FrameProgress))
        {
            return;
        }

        var current = selected?.Playback;
        if (current == null || playback.Id > current.Id
            || (playback.Id == current.Id && playback.SampleTimeMs >= current.SampleTimeMs))
        {
            selected = sample;
        }
    }
}
