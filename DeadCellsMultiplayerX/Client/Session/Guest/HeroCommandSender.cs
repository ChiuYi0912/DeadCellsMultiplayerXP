namespace DeadCellsMultiplayerX.Client.Session.Guest;

using DeadCellsMultiplayerX.Client.World.Heroes.Local;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using Serilog;

internal sealed class HeroCommandSender(
    GuestGameSession session,
    HeroCommandQueue commands,
    MobCombatReports reports
)
{
    private static readonly ILogger logger = Log.ForContext<HeroCommandSender>();
    private Task<bool>? inFlight;
    private HeroCommandMessage[] batch = [];
    private long retryAtMs;

    internal Task CompleteAsync() => this.inFlight ?? Task.CompletedTask;

    internal void Tick(long nowMs)
    {
        if (this.inFlight != null)
        {
            if (!this.inFlight.IsCompleted)
            {
                return;
            }

            var isCompletedSuccessfullyAndInFlightResult = this.inFlight.IsCompletedSuccessfully && this.inFlight.Result;
            if (isCompletedSuccessfullyAndInFlightResult)
            {
                commands.AcknowledgeBatch(this.batch);
            }
            else
            {
                var hasException = this.inFlight.Exception != null;
                if (hasException)
                {
                    logger.Debug(this.inFlight.Exception, "Hero command batch upload failed");
                }
                this.retryAtMs = nowMs + 100;
            }
            this.inFlight = null;
            this.batch = [];
        }

        var cannotRecordActionsOrNowMsBelowRetryAtMs = !session.CanRecordActions || nowMs < this.retryAtMs;
        if (cannotRecordActionsOrNowMsBelowRetryAtMs)
        {
            return;
        }

        const int batchSize = 32;
        reports.FlushMobReports(batchSize);
        this.batch = [.. commands.GetPending(nowMs, batchSize)];
        var batchLengthIsPositive = this.batch.Length > 0;
        if (batchLengthIsPositive)
        {
            this.inFlight = this.SendHeroCommandsAsync(this.batch);
            _ = this.inFlight.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private async Task<bool> SendHeroCommandsAsync(HeroCommandMessage[] commands)
        => await session.Server.SubmitHeroCommands(commands).ConfigureAwait(false);
}
