namespace DeadCellsMultiplayerX.Client.Guest.Session.Rpc;

using DeadCellsMultiplayerX.Networking.Time;
using Microsoft.VisualStudio.Threading;

using DeadCellsMultiplayerX.Networking.Rpc.Contracts;

internal sealed class GuestClockSync(IServerRPC server, SynchronizationContext gameContext, CancellationToken stopToken)
{
    private const long NTP_INTERVAL_MS = 500;

    private readonly ClientTimeSystem timeSystem = new();
    private Task? ntpTask;
    private long lastNtpRequestMs;
    private long lastServerFrameTimeMs = long.MinValue;

    public bool Ready => this.timeSystem.Ready;

    public long SyncedTimeMs => this.timeSystem.SyncedTime;

    public long RttMs => this.timeSystem.RttMs;

    public long OffsetMs => this.timeSystem.OffsetMs;

    public Task CompleteAsync() => this.ntpTask ?? Task.CompletedTask;

    /// <summary>Called once per game frame.</summary>
    public void Tick()
    {
        if (this.timeSystem.Ready)
        {
            return;
        }

        var now = ClientTimeSystem.NowMs();
        var isSampleIntervalPending = now - this.lastNtpRequestMs < NTP_INTERVAL_MS;
        if (isSampleIntervalPending)
        {
            return;
        }

        var hasNtpTaskAndNotNtpTaskIsCompleted = this.ntpTask != null && !this.ntpTask.IsCompleted;
        if (hasNtpTaskAndNotNtpTaskIsCompleted)
        {
            return;
        }

        this.lastNtpRequestMs = now;
        this.ntpTask = this.SampleAsync();
    }

    /// <summary>Called for every received world frame.</summary>
    public void ObserveServerTime(long serverTimeMs)
    {
        var isStaleClockSample = stopToken.IsCancellationRequested || serverTimeMs <= this.lastServerFrameTimeMs;
        if (isStaleClockSample)
        {
            return;
        }

        this.lastServerFrameTimeMs = serverTimeMs;
        this.timeSystem.OnSnapshot(serverTimeMs);
    }

    private async Task SampleAsync()
    {
        var t0 = ClientTimeSystem.NowMs();
        var serverTime = await server.GetTimeStamp().ConfigureAwait(false);
        var t1 = ClientTimeSystem.NowMs();

        await gameContext;
        if (!stopToken.IsCancellationRequested)
        {
            this.timeSystem.AddSample(t0, t1, serverTime);
        }
    }
}
