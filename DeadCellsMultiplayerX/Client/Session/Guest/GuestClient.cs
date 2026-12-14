namespace DeadCellsMultiplayerX.Client.Session.Guest;

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using DeadCellsMultiplayerX.Contracts.Lobby;
using DeadCellsMultiplayerX.Foundation.Versioning;
using DeadCellsMultiplayerX.Networking.Rpc.Contracts;
using DeadCellsMultiplayerX.Networking.Transport;
using Microsoft.VisualStudio.Threading;
using Serilog;
using Save = dc.tool.Save;

/// <summary>Owns the lobby connection and its optional game session.</summary>
internal sealed class GuestClient : IGuestGameSessionHost, IDisposable, System.IAsyncDisposable
{
    // Fields
    private readonly Lock gate = new();
    private readonly BaseNetworkConnection connection;
    private readonly SynchronizationContext gameContext;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TaskCompletionSource started =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource stopped =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ILogger logger = Log.ForContext<GuestClient>();
    private readonly GuestSave hostSave;

    private GuestLifetimeState state;
    private GuestRpcChannel? channel;
    private Task? lobbyLoop;
    private int stopNotified;

    public GuestClient(BaseNetworkConnection connection, SynchronizationContext gameContext)
    {
        this.connection = connection;
        this.gameContext = gameContext;
        this.hostSave = new(this);
    }

    public event Action<GuestClient, bool>? Stopping;

    public LobbyInfo? LobbyInfo { get; private set; }
    public string Guid { get; private set; } = string.Empty;
    internal GuestGameSession? Session { get; private set; }

    string IGuestGameSessionHost.LocalGuid => this.Guid;
    LobbyInfo IGuestGameSessionHost.LobbyInfo => this.LobbyInfo ?? throw new InvalidOperationException("Guest lobby is not initialized.");
    SynchronizationContext IGuestGameSessionHost.GameContext => this.gameContext;
    CancellationToken IGuestGameSessionHost.StopToken => this.lifetime.Token;
    void IGuestGameSessionHost.SetSave(byte[] Data) => this.hostSave.SetSave(Data);

    void IGuestGameSessionHost.RequestStop(bool returnToMenu)
    {
        if (returnToMenu)
        {
            this.RequestStop(true);
        }
        else
        {
            this.Quit();
        }
    }

    public GuestLifetimeState State
    {
        get
        {
            lock (this.gate)
            {
                return this.state;
            }
        }
    }

    public bool IsDisposed => this.State >= GuestLifetimeState.Stopping;

    // Private properties
    [AllowNull]
    private IHostClientRPC Host
    {
        get => field ?? throw new InvalidOperationException(
            "Guest lobby RPC is not initialized.");
        set;
    }

    private bool IsHostReachable =>
        !this.IsDisposed && this.channel?.IsOpen == true;

    // Public methods
    public Task JoinLobbyAsync(string name, CancellationToken cancellationToken = default)
    {
        lock (this.gate)
        {
            ObjectDisposedException.ThrowIf(this.state >= GuestLifetimeState.Stopping, this);

            var isNotCreated = this.state != GuestLifetimeState.Created;
            if (isNotCreated)
            {
                return this.started.Task;
            }

            this.state = GuestLifetimeState.Starting;
        }

        this.RunJoinAsync(name, cancellationToken).ContinueWith(
            this.OnJoinAsync,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default).Unwrap();

        return this.started.Task;
    }

    public void SetName(string name) => this.Host.SetName(name);

    public void SetReady(bool ready) => this.Host.SetReady(ready);

    public Task SetSkinMould(string skinMould) => this.Host.SetSkinMould(skinMould);

    public async Task<long> Ping()
    {
        if (!this.IsHostReachable)
        {
            return -1;
        }

        var started = Stopwatch.GetTimestamp();
        await this.Host.Ping();
        return (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    public async Task RefreshLobbyInfo()
    {
        var lobby = await this.Host.GetLobbyInfo();

        if (!this.IsDisposed)
        {
            this.LobbyInfo = lobby;
        }
    }

    public Task SubmitLevelVote(string levelId)
    {
        if (this.Session == null)
        {
            throw new InvalidOperationException("Guest game session is not initialized.");
        }
        return this.Session.Levels.SubmitLevelVote(levelId);
    }

    public void Quit()
    {
        if (this.IsHostReachable)
        {
            this.Host.Quit();
        }

        this.RequestStop(false);
    }

    // Private methods
    private async Task RunJoinAsync(string name, CancellationToken cancellationToken)
    {
        using var cancellation = cancellationToken.Register(this.Dispose);

        await this.gameContext;

        this.lifetime.Token.ThrowIfCancellationRequested();
        var channel = this.channel = new GuestRpcChannel(this.connection.Stream, "GUEST-LOBBY",
            this.gameContext, this.logger, this.lifetime.Token);
        channel.Disconnected += this.OnLobbyDisconnected;
        this.Host = channel.Attach<IHostClientRPC>();
        channel.Start();

        this.lifetime.Token.ThrowIfCancellationRequested();

        var isVersionMismatch = !await this.Host.CheckVersion(VersionUtils.ModVersion.ToString());
        if (isVersionMismatch)
        {
            throw new InvalidOperationException("Guest lobby version mismatch.");
        }

        this.lifetime.Token.ThrowIfCancellationRequested();

        this.Guid = await this.Host.GetGUID();
        await this.gameContext;
        this.SetName(name);

        var save = Save.Class.tryLoad();
        var skinMould = save.heroSkin.ToString();
        if (skinMould != null)
        {
            await this.SetSkinMould(skinMould);
        }
        this.lifetime.Token.ThrowIfCancellationRequested();

        this.SetReady(false);
        var lobby = await this.Host.GetLobbyInfo();
        await this.gameContext;

        lock (this.gate)
        {
            if (this.state == GuestLifetimeState.Stopping)
            {
                throw new OperationCanceledException(this.lifetime.Token);
            }

            this.LobbyInfo = lobby;
            this.state = GuestLifetimeState.Active;
        }

        this.lobbyLoop = this.RunLobbyLoopAsync().ContinueWith(
            this.OnLobbyLoopAsync,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default).Unwrap();
    }

    private async Task OnJoinAsync(Task joining)
    {
        if (joining.IsCompletedSuccessfully)
        {
            this.started.TrySetResult();
            return;
        }

        var exception = joining.Exception?.InnerException ?? new TaskCanceledException(joining);
        var cancellationToken = this.lifetime.Token;
        var isCancellationRequestedOrIsCanceled = cancellationToken.IsCancellationRequested || joining.IsCanceled;
        if (isCancellationRequestedOrIsCanceled)
        {
            this.started.TrySetCanceled(cancellationToken);
        }
        else
        {
            this.started.TrySetException(exception);
        }

        await this.gameContext;
        if (!this.IsDisposed)
        {
            this.logger.Error(exception, "Guest lobby initialization failed");
            this.RequestStop(false);
        }
    }

    private async Task RunLobbyLoopAsync()
    {
        await Task.Delay(1, this.lifetime.Token);

        while (true)
        {
            var lobby = await this.Host.GetLobbyInfo();
            await this.gameContext;
            this.lifetime.Token.ThrowIfCancellationRequested();
            this.LobbyInfo = lobby;

            if (lobby.CanConnectServer)
            {
                var stream = await this.Host.GetServerStream();
                await this.gameContext;

                lock (this.gate)
                {
                    if (this.state >= GuestLifetimeState.Stopping)
                    {
                        stream.Dispose();
                        return;
                    }

                    try
                    {
                        this.Session = new GuestGameSession(this, stream);
                    }
                    catch
                    {
                        stream.Dispose();
                        throw;
                    }
                }

                await this.Session.StartAsync();
                return;
            }

            await Task.Delay(500, this.lifetime.Token);
        }
    }

    private async Task OnLobbyLoopAsync(Task polling)
    {
        var exception = polling.Exception?.InnerException;
        if (polling.IsCompletedSuccessfully)
        {
            return;
        }

        await this.gameContext;
        if (!this.IsDisposed)
        {
            this.logger.Error(exception ?? new TaskCanceledException(polling),
                "Guest lobby polling/game startup failed");
            this.RequestStop(true);
        }
    }

    private void OnLobbyDisconnected()
    {
        if (!this.IsDisposed)
        {
            this.RequestStop(this.Session != null);
        }
    }

    private void RequestStop(bool returnToMenu)
    {
        this.Dispose();

        var firstStopNotified = Interlocked.Exchange(ref this.stopNotified, 1) == 0;
        if (firstStopNotified)
        {
            this.Stopping?.Invoke(this, returnToMenu);
        }
    }

    public void Dispose() => this.DisposeAsync().AsTask();

    public async ValueTask DisposeAsync()
    {
        bool alreadyStopping;
        lock (this.gate)
        {
            alreadyStopping = this.state >= GuestLifetimeState.Stopping;
            if (!alreadyStopping)
            {
                var neverStarted = this.state == GuestLifetimeState.Created;
                this.state = GuestLifetimeState.Stopping;
                if (neverStarted)
                {
                    this.started.TrySetCanceled();
                }
            }
        }

        if (alreadyStopping)
        {
            await this.stopped.Task;
            return;
        }

        this.lifetime.Cancel();
        var closingSession = this.Session?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        this.channel?.Dispose();
        await this.connection.DisposeAsync().ConfigureAwait(false);

        await this.started.Task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await (this.lobbyLoop ?? Task.CompletedTask).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        await closingSession.ConfigureAwait(false);
        if (this.channel != null)
        {
            await this.channel.DisposeAsync().ConfigureAwait(false);
        }

        this.Session = null;
        this.channel = null;
        this.Host = null;
        this.lifetime.Dispose();
        this.hostSave.Dispose();

        lock (this.gate)
        {
            this.state = GuestLifetimeState.Stopped;
        }
        this.stopped.TrySetResult();
    }
}
