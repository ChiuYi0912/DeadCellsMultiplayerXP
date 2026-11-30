namespace DeadCellsMultiplayerX.Server.World.Loot;

using DeadCellsMultiplayerX.Contracts.Loot;

/// <summary>Retains committed rewards until the winning client acknowledges applying them.</summary>
internal sealed class LootAwardLedger
{
    private const int MaxPendingPerPlayer = 128;
    private readonly Dictionary<string, List<LootAward>> pendingByPlayer = new(StringComparer.Ordinal);
    private long nextId;

    public bool CanRecord(string player) => this.pendingByPlayer.GetValueOrDefault(player)?.Count is null or < MaxPendingPerPlayer;

    public void Record(string player, LootPickedUpData reward)
    {
        if (!this.pendingByPlayer.TryGetValue(player, out var pending))
        {
            pending = [];
            this.pendingByPlayer.Add(player, pending);
        }
        pending.Add(new LootAward { Id = ++this.nextId, WinnerGuid = player, Reward = reward });
    }

    public List<LootAward> Collect() => this.pendingByPlayer.Values.SelectMany(awards => awards).ToList();

    public void Acknowledge(string player, long appliedAward)
    {
        if (appliedAward <= 0 || !this.pendingByPlayer.TryGetValue(player, out var pending)
            || appliedAward > pending[^1].Id)
        {
            return;
        }
        _ = pending.RemoveAll(award => award.Id <= appliedAward);
        if (pending.Count == 0)
        {
            this.pendingByPlayer.Remove(player);
        }
    }

    public void Clear() => this.pendingByPlayer.Clear();
}
