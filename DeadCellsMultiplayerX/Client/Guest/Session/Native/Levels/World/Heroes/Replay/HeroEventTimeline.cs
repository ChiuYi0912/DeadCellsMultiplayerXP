namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Heroes.Replay;

using DeadCellsMultiplayerX.Contracts.HeroMessages;

internal sealed class HeroEventTimeline
{
    private readonly SortedDictionary<long, List<HeroEventMessage>> pending = [];

    public void Enqueue(
        HeroEventMessage message,
        long presentAtMs)
    {
        if (!this.pending.TryGetValue(presentAtMs, out var list))
        {
            this.pending[presentAtMs] = list = [];
        }

        list.Add(message);
    }

    public void Drain(long nowMs, Action<HeroEventMessage> present)
    {
        while (this.pending.Count > 0)
        {
            var first = this.pending.First();
            var keyExceedsNowMs = first.Key > nowMs;
            if (keyExceedsNowMs)
            {
                break;
            }

            var message = first.Value[0];
            first.Value.RemoveAt(0);
            var firstValueIsEmpty = first.Value.Count == 0;
            if (firstValueIsEmpty)
            {
                this.pending.Remove(first.Key);
            }

            present(message);
        }
    }

    public void Clear() => this.pending.Clear();

    public void RemoveHero(string guid)
    {
        foreach (var (time, events) in this.pending.ToArray())
        {
            events.RemoveAll(message => string.Equals(message.CasterGuid, guid, StringComparison.Ordinal));
            var eventsIsEmpty = events.Count == 0;
            if (eventsIsEmpty)
            {
                this.pending.Remove(time);
            }
        }
    }
}
