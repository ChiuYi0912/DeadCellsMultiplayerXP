namespace DeadCellsMultiplayerX.Client.Guest.Session;

using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels;
using DeadCellsMultiplayerX.Client.Guest.Session.Native;
using DeadCellsMultiplayerX.Client.Guest.Session.Recording;
using DeadCellsMultiplayerX.Client.Guest.Session.Rpc;
using DeadCellsMultiplayerX.Client.Guest.Session.Upload;
using DeadCellsMultiplayerX.Contracts.Lobby;
using DeadCellsMultiplayerX.Networking.Rpc;
using DeadCellsMultiplayerX.Networking.Rpc.Contracts;
using Microsoft.VisualStudio.Threading;
using ModCore.Events.Interfaces.Game;
using ModCore.Events;

internal sealed class GuestGameSession : IEventReceiver, IOnFrameUpdate, System.IAsyncDisposable
{
    private readonly IGuestGameSessionHost host;
    private readonly GameRpcChannel channel;
    private readonly GuestGameRpc rpcTarget;
    private readonly GuestGameLifetime game;
    private readonly HeroCommandSender commandSender;
    private readonly GuestFrameUploader uploader;
    private Task startup = Task.CompletedTask;

    internal LocalHeroRecorder Actions { get; }
    internal GuestClockSync Clock { get; }
    internal GuestLevelLoader Levels => this.game.Levels;
    internal ClientWorld? ClientWorld => this.Levels.World;
    internal SynchronizationContext GameContext => this.host.GameContext;
    public string LocalGuid => this.host.LocalGuid;
    public LobbyInfo LobbyInfo { get; }
    public IServerRPC Server { get; }

    internal bool IsDisposed => this.host.IsDisposed;

    public bool UploadBroken => this.uploader.UploadBroken;
    public int LastWorldFrameBytes => this.rpcTarget.LastWorldFrameBytes;
    public long SyncedTimeMs => this.Clock.SyncedTimeMs;
    public long ServerRttMs => this.Clock.RttMs;
    public long ServerClockOffsetMs => this.Clock.OffsetMs;

    internal int PendingCommands => this.Actions.Commands.PendingCount;
    private bool IsConnected => this.rpcTarget.Registered && !this.IsDisposed;

    internal bool CanUploadFrames => this.IsConnected && this.Levels.CanUploadFrames;

    public GuestGameSession(IGuestGameSessionHost host, Stream serverStream)
    {
        this.host = host;
        this.LobbyInfo = host.LobbyInfo;
        this.channel = new(serverStream, "guest-server", host.GameContext, host.StopToken);
        this.Server = this.channel.Attach<IServerRPC>();
        this.Clock = new(this.Server, host.GameContext, host.StopToken);
        this.game = new(this, host.StopToken);
        this.Actions = new(this.Levels, this.Clock, this.LocalGuid);
        this.commandSender = new(this.Server, this.Actions);
        this.uploader = new(this, this.Actions);
        this.rpcTarget = new(this.game, this.uploader, host.StopToken);
        this.channel.Disconnected += this.OnServerDisconnected;
        EventSystem.AddReceiver(this);
    }

    internal Task StartAsync() => this.startup = this.StartGameAsync(this.host.StopToken);

    private async Task StartGameAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        this.channel.Start<IGuestRPC>(this.rpcTarget);
        await this.rpcTarget.RegisterGuest(this.Server, this.LobbyInfo.Guests[this.LocalGuid]);
        await this.GameContext;
        token.ThrowIfCancellationRequested();

        var isOwner = this.LobbyInfo.Owner == this.LocalGuid;
        if (isOwner)
        {
            var save = await GuestSave.ReadLocalAsync(token);
            token.ThrowIfCancellationRequested();
            await this.Server.UploadSavedata(save);
        }

        var loadedGame = await this.game.Loader.Loaded;
        await this.GameContext;
        token.ThrowIfCancellationRequested();
        this.Levels.StartInitialWorld(loadedGame);
    }

    internal void LeaveGame() => this.host.RequestStop(false);

    // Game events
    void IOnFrameUpdate.OnFrameUpdate(double dt)
    {
        if (!this.IsConnected)
        {
            return;
        }

        this.Clock.Tick();
        var nowMs = this.SyncedTimeMs;
        this.commandSender.Tick(nowMs, this.Levels.CanRecordActions);

        if (this.Levels.CanTickWorld)
        {
            this.ClientWorld?.Tick(nowMs);
        }
    }

    internal void ObserveWorldEpoch(int epoch)
    {
        var cannotAcceptEpoch = this.IsDisposed || !this.Levels.TryAcceptWorldEpoch(epoch);
        if (cannotAcceptEpoch)
        {
            return;
        }
        this.uploader.SetEpoch(epoch);
        this.Actions.ObserveEpoch(epoch);
    }

    public async ValueTask DisposeAsync()
    {
        await this.GameContext;
        EventSystem.RemoveReceiver(this);
        var shutdown = this.channel.DisposeAsync();
        // Let a native level callback that initiated shutdown unwind before releasing its world.
        await Task.Yield();
        await this.startup.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await shutdown;
        await this.GameContext;

        var uploads = this.uploader.DisposeAsync();
        this.Actions.Dispose();
        var release = this.game.DisposeAsync();
        await Task.WhenAll(uploads.AsTask(), this.Clock.CompleteAsync(), this.commandSender.CompleteAsync())
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await release;
    }

    private void OnServerDisconnected()
    {
        if (!this.IsDisposed)
        {
            this.host.RequestStop(true);
        }
    }
}
