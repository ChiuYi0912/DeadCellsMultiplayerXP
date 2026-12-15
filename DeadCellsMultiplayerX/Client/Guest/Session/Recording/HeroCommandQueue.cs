namespace DeadCellsMultiplayerX.Client.Guest.Session.Recording;

using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Loadout;

internal sealed class HeroCommandQueue
{
    private const int MAX_PENDING = 128;
    private const long RETENTION_MS = 5000;

    private readonly SortedDictionary<long, PendingCommand> pending = [];

    private int epoch = int.MinValue;
    private long nextCommandId;

    public int PendingCount => this.pending.Count;

    public long NextCommandId() => ++this.nextCommandId;

    public bool TryEnqueue(HeroCommandMessage command, PlayerLoadout? requiredLoadout)
    {
        var cannotEnqueue = command.Epoch != this.epoch || this.pending.Count >= MAX_PENDING;
        if (cannotEnqueue)
        {
            return false;
        }

        this.pending[command.CommandId] = new PendingCommand(
            command,
            command.ClientTimeMs + RETENTION_MS,
            requiredLoadout);

        return true;
    }

    public IReadOnlyList<HeroCommandMessage> GetPending(long nowMs, int maxCount)
    {
        this.Prune(nowMs);

        var pendingIsEmpty = this.pending.Count == 0;
        if (pendingIsEmpty)
        {
            return [];
        }

        var result = new List<HeroCommandMessage>(Math.Min(this.pending.Count, maxCount));
        var includesLoadout = false;
        foreach (var entry in this.pending.Values)
        {
            var hasRequiredLoadout = entry.RequiredLoadout != null;
            if (hasRequiredLoadout)
            {
                var includesLoadoutOrLacksValue = includesLoadout || !entry.Command.RequiredLoadoutFrame.HasValue;
                if (includesLoadoutOrLacksValue)
                {
                    break;
                }
                includesLoadout = true;
            }
            result.Add(entry.Command);
            var resultCountMatchesMaxCount = result.Count == maxCount;
            if (resultCountMatchesMaxCount)
            {
                break;
            }
        }

        return result;
    }

    public bool TryGetRequiredLoadout(long nowMs, int generation, out HeroCommandMessage command, out PlayerLoadout loadout)
    {
        this.Prune(nowMs);
        foreach (var entry in this.pending.Values)
        {
            if (entry.RequiredLoadout != null)
            {
                var heroGenerationMatchesGeneration = entry.Command.HeroGeneration == generation;
                if (heroGenerationMatchesGeneration)
                {
                    command = entry.Command;
                    loadout = entry.RequiredLoadout;
                    return true;
                }
            }
        }
        command = null!;
        loadout = null!;
        return false;
    }

    public void AcknowledgeBatch(HeroCommandMessage[] commands)
    {
        foreach (var command in commands)
        {
            var commandEpochMatchesEpoch = command.Epoch == this.epoch;
            if (commandEpochMatchesEpoch)
            {
                this.pending.Remove(command.CommandId);
            }
        }
    }

    public bool Acknowledge(HeroEventMessage message, CommandResultData result, string localGuid)
    {
        var cannotAcknowledge = result.Accepted != (result.Rejection == HeroRejection.None)
            || message.Epoch != this.epoch || message.CommandId <= 0
            || !string.Equals(message.CasterGuid, localGuid, StringComparison.Ordinal);
        if (cannotAcknowledge)
        {
            return false;
        }
        return this.pending.Remove(message.CommandId);
    }

    public bool ObserveEpoch(int value)
    {
        var valueAtMostEpoch = value <= this.epoch;
        if (valueAtMostEpoch)
        {
            return false;
        }

        this.epoch = value;
        this.Clear();
        return true;
    }

    public void Clear()
    {
        this.pending.Clear();
        this.nextCommandId = 0;
    }

    public void DiscardPending() => this.pending.Clear();

    private void Prune(long nowMs)
    {
        List<long>? expired = null;
        foreach (var (id, entry) in this.pending)
        {
            var expiresAtMsExceedsNowMs = entry.ExpiresAtMs > nowMs;
            if (expiresAtMsExceedsNowMs)
            {
                break;
            }
            var typeIdMatchesRange = entry.Command.TypeId is not (HeroMessageIds.MobKillReport or HeroMessageIds.MobDamageReport);
            if (typeIdMatchesRange)
            {
                (expired ??= []).Add(id);
            }
        }
        if (expired != null)
        {
            foreach (var id in expired)
            {
                this.pending.Remove(id);
            }
        }
    }

    private readonly record struct PendingCommand(
        HeroCommandMessage Command,
        long ExpiresAtMs,
        PlayerLoadout? RequiredLoadout);
}
