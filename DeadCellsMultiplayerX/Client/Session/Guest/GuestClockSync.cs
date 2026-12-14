namespace DeadCellsMultiplayerX.Client.Session.Guest;

using DeadCellsMultiplayerX.Networking.Time;
using Microsoft.VisualStudio.Threading;

internal sealed class GuestClockSync(GuestGameSession session)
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
        var isNotConnectedOrReady = !session.IsConnected || this.timeSystem.Ready;
        if (isNotConnectedOrReady)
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
        var isStaleClockSample = session.IsDisposed || serverTimeMs <= this.lastServerFrameTimeMs;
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
        var serverTime = await session.Server.GetTimeStamp().ConfigureAwait(false);
        var t1 = ClientTimeSystem.NowMs();

        await session.GameContext;
        if (!session.IsDisposed)
        {
            this.timeSystem.AddSample(t0, t1, serverTime);
        }
    }
}
