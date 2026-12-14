namespace DeadCellsMultiplayerX.Simulation.Actions;

using DeadCellsMultiplayerX.Contracts.HeroMessages;

public sealed class CommandLedger
{
    private const int CAPACITY = 128;

    private readonly Dictionary<long, HeroEventMessage[]> results = [];
    private readonly Queue<long> order = new(CAPACITY);
    private long highestStarted;

    public bool TryGetCached(long commandId, out HeroEventMessage[]? result)
        => this.results.TryGetValue(commandId, out result);

    public bool TryBegin(long commandId)
    {
        var commandIdAtMostHighestStarted = commandId <= this.highestStarted;
        if (commandIdAtMostHighestStarted)
        {
            return false;
        }

        this.highestStarted = commandId;
        return true;
    }

    public void Record(long commandId, HeroEventMessage[] result)
    {
        if (this.results.ContainsKey(commandId))
        {
            this.results[commandId] = result;
            return;
        }

        this.results[commandId] = result;
        this.order.Enqueue(commandId);

        while (this.order.Count > CAPACITY)
        {
            _ = this.results.Remove(this.order.Dequeue());
        }
    }

    public void Clear()
    {
        this.highestStarted = 0;
        this.results.Clear();
        this.order.Clear();
    }
}
