namespace DeadCellsMultiplayerX.Server.Session.Rpc;

using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Contracts.Lobby;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Networking.Rpc;
using DeadCellsMultiplayerX.Networking.Rpc.Contracts;
using Microsoft.VisualStudio.Threading;
using Nerdbank.Streams;
using Serilog;
using StreamJsonRpc;

internal sealed class ServerGuestConnection : IDisposable, System.IAsyncDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private Task? shutdown;
    private readonly GameRpcChannel channel;
    private readonly IGuestRPC guest;
    private readonly List<Task> notifications = [];
    private Task? versionDisconnectTask;
    private const int MaxInFlight = 8;
    private readonly List<Task> sending = [with(MaxInFlight)];
    private long nextSequence;

    internal ILogger Logger { get; }
    internal CancellationToken DisposeToken { get; }
    internal bool IsDisposed => this.DisposeToken.IsCancellationRequested;
    internal bool IsOwner { get; }
    internal string ConnectionGuid { get; }
    internal GuestInfo? GuestInfo { get; private set; }
    internal bool Registered => this.GuestInfo != null;
    internal ServerGameSession Session { get; }

    internal ServerGuestConnection(ServerGameSession session, Stream stream,
        MultiplexingStream.Channel outerChannel, string guid, bool isOwner)
    {
        this.Session = session;
        this.ConnectionGuid = guid;
        this.IsOwner = isOwner;
        this.Logger = Log.ForContext("SourceContext", "Server-Guest-" + guid);
        this.DisposeToken = this.lifetime.Token;
        this.channel = new(stream, "server-guest", session.GameContext, this.DisposeToken, outerChannel);
        this.channel.Disconnected += this.Dispose;
        this.guest = this.channel.Attach<IGuestRPC>();
    }

    internal void Listen() => this.channel.Start<IServerRPC>(new ServerGuestRpc(this));

    internal void Register(GuestInfo info)
    {
        var joining = !this.Registered;
        this.GuestInfo = info;
        if (joining)
        {
            this.Session.Guests.Joined(this);
        }
    }

    internal void RejectVersion() => this.versionDisconnectTask ??= this.DisconnectAfterVersionMismatchAsync();

    private async Task DisconnectAfterVersionMismatchAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(5), this.DisposeToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (!this.IsDisposed)
        {
            this.Dispose();
        }
    }

    internal Task<ClientFrameBundle> RequestClientFrames(ClientFrameRangeRequest request)
        => this.guest.RequestClientFrames(request);

    internal void SendFrames(IReadOnlyList<WorldFrame> history)
    {
        this.sending.RemoveAll(static send => send.IsCompleted);
        var first = history[0].Sequence;
        var historyExpired = this.nextSequence < first;
        if (historyExpired)
        {
            this.nextSequence = history[^1].Sequence;
        }

        var index = (int)(this.nextSequence - first);
        while (index < history.Count && this.sending.Count < MaxInFlight)
        {
            this.sending.Add(this.SendAsync(history[index++]));
            this.nextSequence++;
        }
    }

    private async Task SendAsync(WorldFrame frame)
    {
        try
        {
            await this.guest.SyncWorldFrame(frame).ConfigureAwait(false);
        }
        catch (ConnectionLostException)
        {
            // The channel reports disconnects, including outstanding writes.
        }
        catch (Exception ex) when (this.IsDisposed && ex is OperationCanceledException or ObjectDisposedException) { }
        catch (Exception ex)
        {
            this.Logger.Warning(ex, "World frame send failed");
        }
    }

    internal void NotifyInitialLevel(byte[] data) => this.notifications.Add(this.NotifyInitialLevelAsync(data));

    internal void NotifyNextLevel(LevelTransitionCommand command)
    {
        this.nextSequence = 0;
        this.notifications.RemoveAll(task => task.IsCompleted);
        this.notifications.Add(this.NotifyNextLevelAsync(command));
    }

    private async Task NotifyInitialLevelAsync(byte[] data)
    {
        try
        {
            await this.guest.EnterNewLevel(data).WaitAsync(this.DisposeToken);
        }
        catch (OperationCanceledException) when (this.IsDisposed) { }
        catch (Exception ex) { this.Logger.Warning(ex, "Initial level notification failed"); }
    }

    private async Task NotifyNextLevelAsync(LevelTransitionCommand command)
    {
        try
        {
            await this.guest.EnterNextLevel(command).WaitAsync(this.DisposeToken);
        }
        catch (OperationCanceledException) when (this.IsDisposed) { }
        catch (Exception ex) { this.Logger.Warning(ex, "EnterNextLevel RPC failed: {Guid}", this.ConnectionGuid); }
    }

    public void Dispose() => _ = this.DisposeAsync().AsTask();

    public async ValueTask DisposeAsync()
    {
        await this.Session.GameContext;
        await (this.shutdown ??= CloseAsync());

        async Task CloseAsync()
        {
            this.lifetime.Cancel();
            this.Session.Guests.Remove(this);
            await this.channel.DisposeAsync();
            await Task.WhenAll(this.notifications);
            await Task.WhenAll(this.sending);
            await (this.versionDisconnectTask ?? Task.CompletedTask);
            await this.Session.GameContext;
            this.Session.Guests.Closed(this);
            this.lifetime.Dispose();
        }
    }
}
