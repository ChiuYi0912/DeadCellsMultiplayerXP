namespace DeadCellsMultiplayerX.Client.Session.Guest;

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using DeadCellsMultiplayerX.Client.Integration.Hooks;
using DeadCellsMultiplayerX.Contracts.Lobby;
using DeadCellsMultiplayerX.Foundation.Versioning;
using DeadCellsMultiplayerX.Networking.Rpc.Contracts;
using DeadCellsMultiplayerX.Networking.Transport;
using Microsoft.VisualStudio.Threading;
using Serilog;
using Serilog.Events;
using StreamJsonRpc;
using Save = dc.tool.Save;

/// <summary>Owns the lobby connection and its optional game session.</summary>
internal sealed class GuestClient(BaseNetworkConnection connection, SynchronizationContext gameContext)
    : IGuestGameSessionHost, IDisposable, System.IAsyncDisposable
{
    // Fields
    private readonly Lock gate = new();
    private readonly BaseNetworkConnection connection = connection;
    private readonly SynchronizationContext gameContext = gameContext;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TaskCompletionSource started =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource stopped =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ILogger logger = Log.ForContext<GuestClient>();

    private GuestLifetimeState state;
    private GuestRpcChannel? channel;
    private Task? lobbyLoop;
    private int stopNotified;

    // Events
    public event Action<GuestClient, bool>? Stopping;

    // Public properties
    public LobbyInfo? LobbyInfo { get; private set; }
    public string Guid { get; private set; } = string.Empty;
    internal GuestGameSession? Session { get; private set; }

    string IGuestGameSessionHost.LocalGuid => this.Guid;
    LobbyInfo IGuestGameSessionHost.LobbyInfo => this.LobbyInfo ?? throw new InvalidOperationException("Guest lobby is not initialized.");
    SynchronizationContext IGuestGameSessionHost.GameContext => this.gameContext;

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

    public bool IsDisposed
    {
        get
        {
            lock (this.gate)
            {
                return this.state >= GuestLifetimeState.Stopping;
            }
        }
    }

    // Private properties
    [AllowNull]
    private IHostClientRPC Host
    {
        get => field ?? throw new InvalidOperationException(
            "Guest lobby RPC is not initialized.");
        set;
    }

    private bool IsHostReachable =>
        !this.IsDisposed && this.channel?.Rpc.IsDisposed == false;

    // Public methods
    public Task JoinLobbyAsync(string name, CancellationToken cancellationToken = default)
    {
        lock (this.gate)
        {
            ObjectDisposedException.ThrowIf(this.state >= GuestLifetimeState.Stopping, this);

            if (this.state != GuestLifetimeState.Created)
            {
                return this.started.Task;
            }

            this.state = GuestLifetimeState.Starting;
        }

        _ = this.RunJoinAsync(name, cancellationToken).ContinueWith(
            this.OnJoinCompletedAsync,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default).Unwrap();
        return this.started.Task;
    }

    public void Dispose() => _ = this.StopAsync();

    public ValueTask DisposeAsync() => new(this.StopAsync());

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
        return ((IGuestGameHookHost)this.Session).SubmitLevelVote(levelId);
    }

    public void Quit()
    {
        try
        {
            if (this.IsHostReachable)
            {
                this.Host.Quit();
            }
        }
        catch (Exception ex)
        {
            this.logger.Debug(ex, "Guest quit notification failed");
        }
        finally
        {
            this.RequestStop(false);
        }
    }

    // Private methods
    private async Task RunJoinAsync(string name, CancellationToken cancellationToken)
    {
        // UI cancellation applies to joining, not to the entire game lifetime.
        using var cancellation = cancellationToken.Register(this.Dispose);

        await this.gameContext;
        this.lifetime.Token.ThrowIfCancellationRequested();

        this.channel = new GuestRpcChannel(this.connection.Stream, "guest-lobby", this.logger);
        var rpc = this.channel.Rpc;
        this.Host = rpc.Attach<IHostClientRPC>();
        rpc.Disconnected += this.OnDisconnected;
        rpc.StartListening();
        this.lifetime.Token.ThrowIfCancellationRequested();

        if (!await this.Host.CheckVersion(VersionUtils.ModVersion.ToString()))
        {
            throw new InvalidOperationException("Guest lobby version mismatch.");
        }

        this.lifetime.Token.ThrowIfCancellationRequested();
        this.Guid = await this.Host.GetGUID();
        await this.gameContext;
        this.lifetime.Token.ThrowIfCancellationRequested();
        this.SetName(name);

        var skinMould = this.ResolveLocalSkinMould();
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
            if (this.state >= GuestLifetimeState.Stopping)
            {
                throw new OperationCanceledException(this.lifetime.Token);
            }

            this.LobbyInfo = lobby;
            this.state = GuestLifetimeState.Active;
        }

        this.lobbyLoop = this.RunLobbyLoopAsync().ContinueWith(
            this.OnLobbyLoopCompletedAsync,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default).Unwrap();
    }

    private async Task OnJoinCompletedAsync(Task joining)
    {
        if (joining.IsCompletedSuccessfully)
        {
            this.started.TrySetResult();
            return;
        }

        var exception = joining.Exception?.InnerException ?? new TaskCanceledException(joining);
        var cancellationToken = this.lifetime.Token;
        if (cancellationToken.IsCancellationRequested || joining.IsCanceled)
        {
            this.started.TrySetCanceled(cancellationToken);
        }
        else
        {
            this.started.TrySetException(exception);
        }

        // Shutdown joins this signal, so complete it before notifying the owner.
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
                // Await the actual resource-producing operation. WaitAsync(token)
                // would abandon a late stream without an owner.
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
                        try
                        {
                            stream.Dispose();
                        }
                        catch (Exception ex)
                        {
                            this.logger.Warning(
                                ex,
                                "Unclaimed game stream cleanup failed");
                        }

                        throw;
                    }
                }

                await this.Session.StartAsync();
                return;
            }

            await Task.Delay(500, this.lifetime.Token);
        }
    }

    private async Task OnLobbyLoopCompletedAsync(Task polling)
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

    private void OnDisconnected(object? sender, JsonRpcDisconnectedEventArgs e)
    {
        if (e.Reason == DisconnectedReason.LocallyDisposed || this.IsDisposed)
        {
            return;
        }

        this.logger.Warning(
            e.Exception,
            "Guest lobby disconnected: {Reason}: {Description}",
            e.Reason,
            e.Description);

        this.RequestStop(this.Session != null);
    }

    private void RequestStop(bool returnToMenu)
    {
        this.Dispose();

        if (Interlocked.Exchange(ref this.stopNotified, 1) == 0)
        {
            this.Stopping?.Invoke(this, returnToMenu);
        }
    }

    private Task StopAsync()
    {
        lock (this.gate)
        {
            if (this.state >= GuestLifetimeState.Stopping)
            {
                return this.stopped.Task;
            }

            if (this.state == GuestLifetimeState.Created)
            {
                this.started.TrySetCanceled();
            }

            this.state = GuestLifetimeState.Stopping;
        }

        this.lifetime.Cancel();
        this.Session?.Dispose();
        this.channel?.Dispose();
        _ = this.FinishStopAsync().ContinueWith(
            this.OnStopCompleted,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return this.stopped.Task;
    }

    private async Task FinishStopAsync()
    {
        await this.CleanupAsync(() => this.connection.DisposeAsync().AsTask(),
            "QUIC shutdown").ConfigureAwait(false);

        await this.ObserveShutdownAsync(this.started.Task, "lobby initialization during shutdown");

        if (this.lobbyLoop != null)
        {
            await this.ObserveShutdownAsync(this.lobbyLoop, "lobby polling during shutdown");
        }

        // Stop again after joining startup to include resources published
        // concurrently with the original stop request.
        var session = this.Session;
        if (session != null)
        {
            await this.CleanupAsync(() => session.DisposeAsync().AsTask(), "game session shutdown");
        }

        var channel = this.channel;
        if (channel != null)
        {
            await this.CleanupAsync(() => channel.DisposeAsync().AsTask(), "lobby RPC shutdown");
        }

        this.Session = null;
        this.channel = null;
        this.Host = null;
    }

    private void OnStopCompleted(Task shutdown)
    {
        var exception = shutdown.Exception;
        try
        {
            this.lifetime.Dispose();
        }
        finally
        {
            lock (this.gate)
            {
                this.state = GuestLifetimeState.Stopped;
            }

            this.stopped.TrySetResult();
        }

        if (exception != null)
        {
            this.logger.Warning(exception, "Guest shutdown failed");
        }
    }

    private Task CleanupAsync(Func<Task> cleanup, string operation)
        => this.ObserveShutdownAsync(Task.CompletedTask.ContinueWith(
            _ => cleanup(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default).Unwrap(), operation, LogEventLevel.Warning);

    private Task ObserveShutdownAsync(
        Task task, string operation, LogEventLevel level = LogEventLevel.Debug)
        => task.ContinueWith(
            completed =>
            {
                if (completed.IsFaulted)
                {
                    this.logger.Write(level, completed.Exception,
                        "Guest {Operation} failed", operation);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    private string? ResolveLocalSkinMould()
    {
        var save = Save.Class.tryLoad();

        if (save is null)
        {
            this.logger.Warning(
                "Local save data is unavailable; skin mould sync skipped.");
            return null;
        }

        return save.heroSkin.ToString();
    }
}
