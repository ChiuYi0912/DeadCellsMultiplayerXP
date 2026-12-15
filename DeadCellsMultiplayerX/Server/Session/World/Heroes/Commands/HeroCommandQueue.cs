namespace DeadCellsMultiplayerX.Server.Session.World.Heroes.Commands;

using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Networking.HeroMessages;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Frames;

internal sealed class HeroCommandQueue(ServerHeroRoster heroes, ClientFrameCollector frames) : IDisposable
{
    private sealed record CommandBatch(string Guid, HeroCommandMessage[] Commands, long? LoadoutFrame,
        TaskCompletionSource<bool> Completion);

    private readonly Queue<CommandBatch> pending = [];
    private bool disposed;

    public Task<bool> Enqueue(string senderGuid, HeroCommandMessage[] commands)
    {
        if (this.disposed || commands == null)
        {
            return Task.FromResult(false);
        }

        var invalidBatch = commands.Length is 0 or > 32 || this.pending.Count >= 64
            || !heroes.TryGet(senderGuid, out _);
        if (invalidBatch)
        {
            return Task.FromResult(false);
        }

        long previous = 0;
        long? loadoutFrame = null;
        foreach (var command in commands)
        {
            if (command == null)
            {
                return Task.FromResult(false);
            }

            var isInvalidCommandInBatch = command.CommandId <= previous || command.Epoch != frames.Epoch
                || command.Payload == null || command.Payload.Length > HeroMessageCatalog.DefaultMaxPayloadBytes;
            if (isInvalidCommandInBatch)
            {
                return Task.FromResult(false);
            }
            previous = command.CommandId;
            if (command.RequiredLoadoutFrame is long sequence)
            {
                var invalidLoadoutDependency = command.TypeId != HeroMessageIds.SkillUse || loadoutFrame.HasValue || sequence < 0;
                if (invalidLoadoutDependency)
                {
                    return Task.FromResult(false);
                }
                loadoutFrame = sequence;
            }
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        this.pending.Enqueue(new(senderGuid, commands, loadoutFrame, completion));
        return completion.Task;
    }

    internal void Drain(HeroCommandExecution execution)
    {
        var count = this.pending.Count;
        while (count-- > 0 && this.pending.TryDequeue(out var batch))
        {
            var staleBatch = this.disposed || !frames.TryGetHeroState(batch.Guid, out var current)
                || batch.Commands[^1].HeroGeneration > current.HeroGeneration
                || (batch.LoadoutFrame is long sequence && !frames.HasDeliveredFrame(batch.Guid, sequence));
            if (staleBatch)
            {
                batch.Completion.TrySetResult(false);
                continue;
            }

            var completed = false;
            try
            {
                foreach (var command in batch.Commands)
                {
                    execution.Execute(batch.Guid, command);
                }
                completed = true;
            }
            finally
            {
                batch.Completion.TrySetResult(completed);
            }
        }
    }

    public void Dispose()
    {
        this.disposed = true;
        while (this.pending.TryDequeue(out var batch))
        {
            batch.Completion.TrySetResult(false);
        }
    }
}
