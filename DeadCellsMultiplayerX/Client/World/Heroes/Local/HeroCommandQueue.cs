namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;

/// <summary>
/// 未确认动作命令队列
/// </summary>
internal sealed class HeroCommandQueue
{
    private const int MAX_PENDING = 64;
    private const long RETENTION_MS = 5000;

    private readonly SortedDictionary<long, PendingCommand> pending = [];

    private int epoch = int.MinValue;
    private long nextCommandId;

    public int PendingCount => this.pending.Count;

    public long NextCommandId() => ++this.nextCommandId;

    public void Enqueue(HeroCommandMessage command)
    {
        if (command == null || command.CommandId <= 0)
        {
            return;
        }

        this.pending[command.CommandId] = new PendingCommand(
            command,
            command.ClientTimeMs + RETENTION_MS);

        while (this.pending.Count > MAX_PENDING)
        {
            _ = this.pending.Remove(this.pending.Keys.First());
        }
    }

    public IReadOnlyList<HeroCommandMessage> GetPending(long nowMs)
    {
        this.Prune(nowMs);

        if (this.pending.Count == 0)
        {
            return [];
        }

        var result = new List<HeroCommandMessage>(this.pending.Count);
        foreach (var entry in this.pending.Values)
        {
            result.Add(entry.Command);
        }

        return result;
    }

    public bool Acknowledge(HeroEventMessage message, CommandResultData result, string localGuid)
    {
        if (result.Accepted != (result.Rejection == HeroRejection.None)
            || message.Epoch != this.epoch || message.CommandId <= 0
            || !string.Equals(message.CasterGuid, localGuid, StringComparison.Ordinal))
        {
            return false;
        }
        return this.pending.Remove(message.CommandId);
    }

    public bool ObserveEpoch(int value)
    {
        if (value <= this.epoch)
        {
            return false;
        }

        this.epoch = value;
        this.pending.Clear();
        this.nextCommandId = 0;
        return true;
    }

    public void Clear()
    {
        this.pending.Clear();
        this.nextCommandId = 0;
    }

    private void Prune(long nowMs)
    {
        while (this.pending.Count > 0)
        {
            var first = this.pending.First();
            if (first.Value.ExpiresAtMs > nowMs)
            {
                break;
            }

            _ = this.pending.Remove(first.Key);
        }
    }

    private readonly record struct PendingCommand(
        HeroCommandMessage Command,
        long ExpiresAtMs);
}
