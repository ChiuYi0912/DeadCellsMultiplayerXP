namespace DeadCellsMultiplayerX.Server.Session;

using DeadCellsMultiplayerX.Networking.Time;
using DeadCellsMultiplayerX.Server.Session.Native;
using DeadCellsMultiplayerX.Server.Worker;
using DeadCellsMultiplayerX.Server.Session.World;
using Microsoft.VisualStudio.Threading;
using ModCore.Events;
using ModCore.Events.Interfaces.Game;
using Serilog;

internal sealed class ServerGameSession : IEventReceiver, IOnFrameUpdate, IDisposable, System.IAsyncDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly TaskCompletionSource<Task> stopping = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread gameThread = Thread.CurrentThread;
    private readonly ServerTransport transport;
    private readonly Task hostConnection;

    internal ILogger Logger { get; } = Log.ForContext<ServerGameSession>();
    internal ServerTimeSystem Clock { get; } = new();
    internal ServerGuests Guests { get; }
    internal ServerGameLifetime Game { get; }
    internal ServerWorld? World => this.Game.Levels.World;
    internal CancellationToken DisposeToken { get; }
    internal bool IsDisposed => this.DisposeToken.IsCancellationRequested;
    internal Task Completion { get; }
    internal SynchronizationContext GameContext { get; } =
        ModCore.Modules.Game.SynchronizationContext ?? throw new InvalidOperationException("Missing game context.");

    internal ServerGameSession(ServerSave save)
    {
        this.Completion = this.stopping.Task.Unwrap();
        this.DisposeToken = this.lifetime.Token;
        this.Clock.Start();
        this.Guests = new(this);
        this.Game = new(this, save);
        this.transport = new(this.Logger);
        EventSystem.AddReceiver(this);
        this.hostConnection = this.ListenToHostAsync();
    }

    internal void VerifyGameThread()
    {
        var wrongThread = Thread.CurrentThread != this.gameThread;
        if (wrongThread)
        {
            throw new InvalidOperationException("Server state belongs to the game thread.");
        }
    }

    private async Task ListenToHostAsync()
    {
        try
        {
            await this.transport.RunAsync(this.Guests).ConfigureAwait(false);
            this.Dispose();
        }
        catch (Exception) when (this.IsDisposed) { }
        catch (Exception ex)
        {
            this.Logger.Error(ex, "Host transport failed");
            this.Dispose();
        }
    }

    void IOnFrameUpdate.OnFrameUpdate(double dt)
    {
        this.Clock.Tick();
        var world = this.World;
        if (world?.Tick(dt) != null)
        {
            this.Guests.Broadcast(world.Frames.History);
        }
    }

    public void Dispose() => _ = this.DisposeAsync().AsTask();

    public async ValueTask DisposeAsync()
    {
        await this.GameContext;
        if (!this.IsDisposed)
        {
            this.stopping.SetResult(CloseAsync());
        }
        await this.Completion;

        async Task CloseAsync()
        {
            EventSystem.RemoveReceiver(this);
            this.lifetime.Cancel();
            this.transport.StopAccepting();
            var guests = this.Guests.DisposeAsync();
            await this.Game.DisposeAsync();
            await guests;
            await this.hostConnection;
            await this.transport.DisposeAsync();
            this.lifetime.Dispose();
        }
    }
}
