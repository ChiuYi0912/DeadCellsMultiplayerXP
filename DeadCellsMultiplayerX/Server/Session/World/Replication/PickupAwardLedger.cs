namespace DeadCellsMultiplayerX.Server.Session.World.Replication;

using DeadCellsMultiplayerX.Contracts.Entities;

/// <summary>Retains committed rewards until the winning client acknowledges applying them.</summary>
internal sealed class PickupAwardLedger<TReward> where TReward : class
{
    private const int MaxPendingPerPlayer = 128;
    private readonly Dictionary<string, List<PickupAward<TReward>>> pendingByPlayer = [with(StringComparer.Ordinal)];
    private long nextId;

    public bool CanRecord(string player) => this.pendingByPlayer.GetValueOrDefault(player)?.Count is null or < MaxPendingPerPlayer;

    public long Record(string player, TReward reward)
    {
        if (!this.pendingByPlayer.TryGetValue(player, out var pending))
        {
            pending = [];
            this.pendingByPlayer.Add(player, pending);
        }
        var id = ++this.nextId;
        pending.Add(new PickupAward<TReward> { Id = id, WinnerGuid = player, Reward = reward });
        return id;
    }

    public List<PickupAward<TReward>> Collect() => [.. this.pendingByPlayer.Values.SelectMany(awards => awards)];

    public void Acknowledge(string player, long appliedAward)
    {
        var appliedAwardIsNonpositive = appliedAward <= 0;
        if (appliedAwardIsNonpositive || !this.pendingByPlayer.TryGetValue(player, out var pending)
            || appliedAward > pending[^1].Id)
        {
            return;
        }

        pending.RemoveAll(award => award.Id <= appliedAward);

        var pendingIsEmpty = pending.Count == 0;
        if (pendingIsEmpty)
        {
            this.pendingByPlayer.Remove(player);
        }
    }

    public void Clear() => this.pendingByPlayer.Clear();
}
