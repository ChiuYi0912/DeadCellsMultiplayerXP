namespace DeadCellsMultiplayerX.Client.Session.Guest;

using System.Diagnostics.CodeAnalysis;
using dc.en;
using DeadCellsMultiplayerX.Client.UI.DebugTools;
using DeadCellsMultiplayerX.Client.World;
using DeadCellsMultiplayerX.Client.World.Heroes.Local;
using DeadCellsMultiplayerX.Client.World.Items;
using DeadCellsMultiplayerX.Client.World.Loot;
using DeadCellsMultiplayerX.Client.World.Mobs;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Lobby;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Entities;
using DeadCellsMultiplayerX.Gameplay.Heroes;
using DeadCellsMultiplayerX.Networking.Rpc.Contracts;
using Microsoft.VisualStudio.Threading;
using ModCore.Events;
using ModCore.Events.Interfaces.Game;
using Serilog;

internal sealed class GuestGameSession : IEventReceiver,
      IOnFrameUpdate,
      System.IAsyncDisposable
{
    // Session lifetime and transport
    private readonly CancellationToken stopToken;
    private readonly Stream serverStream;
    private readonly IGuestGameSessionHost host;
    private readonly GuestGameRpc rpcTarget;
    private readonly TaskCompletionSource startupCompleted =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly ILogger Logger = Log.ForContext<GuestGameSession>();
    private GuestRpcChannel? channel;

    // Initial save loading
    private readonly GuestGameLoader gameLoader;
    private readonly TaskCompletionSource initialWorldStarted =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private dc.pr.Game? initialGame;
    private bool protocolValidated;

    // Game bindings and local actions
    private readonly LocalHeroActionRecorder localActions;
    private readonly HookGroup sessionHooks = new();
    private readonly HookGroup actionHooks = new();
    private readonly HeroCommandSender commandSender;
    private readonly HeroCombatVisuals visuals;
    private readonly HeroAttackOrigins origins;
    private readonly MobCombatReports reports;

    // Level and world lifecycle
    internal GuestLevelLoader Levels { get; }
    private TaskCompletionSource? worldCreationCompleted;
    private TaskCompletionSource? worldReleaseCompleted;

    private GuestClockSync Clock { get; }
    private GuestFrameUploader Uploader { get; }

    //public
    public static dc.pr.Game Game => dc.pr.Game.Class.ME;

    public string LocalGuid { get; }
    public LobbyInfo LobbyInfo { get; }

    [AllowNull]
    public IServerRPC Server { get; private set; }

    internal bool IsDisposed => this.host.IsDisposed;

    public bool UploadBroken => this.Uploader.UploadBroken;
    public int LastWorldFrameBytes => this.rpcTarget.LastWorldFrameBytes;
    public long SyncedTimeMs => this.Clock.SyncedTimeMs;
    public long ServerRttMs => this.Clock.RttMs;
    public long ServerClockOffsetMs => this.Clock.OffsetMs;

    internal ClientWorld? ClientWorld { get; private set; }
    internal int PendingCommands => this.localActions.Commands.PendingCount;
    internal bool IsConnected => this.protocolValidated && !this.IsDisposed;
    internal SynchronizationContext GameContext { get; }

    internal bool CanUploadFrames => this.IsConnected && this.Levels.CanUploadFrames;
    internal bool CanRecordActions => !this.IsDisposed && this.Levels.CanRecordActions;
    internal bool CanTickWorld => !this.IsDisposed && this.Levels.CanTickWorld;

    public GuestGameSession(IGuestGameSessionHost host, Stream serverStream)
    {
        this.host = host;
        this.stopToken = host.StopToken;
        this.LocalGuid = host.LocalGuid;
        this.LobbyInfo = host.LobbyInfo;
        this.serverStream = serverStream;
        this.GameContext = host.GameContext;
        this.gameLoader = new GuestGameLoader(this.GameContext);
        this.localActions = new LocalHeroActionRecorder(this);

        this.Levels = new GuestLevelLoader(this);
        this.origins = new HeroAttackOrigins(this.localActions);
        this.visuals = new HeroCombatVisuals(this.localActions, this.origins);
        this.reports = new MobCombatReports(this.localActions, this.origins, this);
        this.commandSender = new HeroCommandSender(this, this.localActions.Commands, this.reports);
        this.Clock = new GuestClockSync(this);
        this.Uploader = new GuestFrameUploader(this, this.localActions, this.visuals);
        this.rpcTarget = new GuestGameRpc(host, this, this.Uploader);
    }

    internal bool CanAcceptWorldFramesForEpoch(int epoch)
        => !this.IsDisposed && this.Levels.CanAcceptWorldFramesForEpoch(epoch);

    internal bool CanRepairHeroTargetability(Hero hero)
        => !this.IsDisposed && ReferenceEquals(hero, Game?.hero)
            && this.Levels.CanRecordActions;

    // Session startup and initial loading
    internal Task StartAsync()
    {
        this.RunStartupAsync().ContinueWith(
            this.OnStartupCompletedAsync,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default).Unwrap();
        return this.startupCompleted.Task;
    }

    private async Task RunStartupAsync()
    {
        await this.GameContext;
        this.stopToken.ThrowIfCancellationRequested();
        this.InstallGameBindings();

        ObjectDisposedException.ThrowIf(this.IsDisposed, this);

        this.channel = new GuestRpcChannel(
            this.serverStream,
            "guest-server",
            this.GameContext,
            this.stopToken
        );
        this.channel.Disconnected += this.OnServerDisconnected;
        this.Server = this.channel.Attach<IServerRPC>();
        this.channel.Start(this.rpcTarget);

        await this.rpcTarget.RegisterGuest(
            this.Server,
            this.LobbyInfo.Guests[this.LocalGuid],
            this.stopToken
        );

        await this.GameContext;

        this.protocolValidated = true;
        this.TryStartInitialWorld();

        var IsServerOwner = this.LobbyInfo.Owner == this.LocalGuid;
        if (IsServerOwner)
        {
            await this.gameLoader.guestSave.UploadOwnerSave(this, this.stopToken);
        }

        await this.initialWorldStarted.Task.WaitAsync(this.stopToken);
        this.stopToken.ThrowIfCancellationRequested();
    }

    private async Task OnStartupCompletedAsync(Task startup)
    {
        if (startup.IsCompletedSuccessfully)
        {
            this.startupCompleted.TrySetResult();
            return;
        }

        var exception = startup.Exception?.InnerException ?? new TaskCanceledException(startup);
        var cancellationToken = this.stopToken;
        var isCancellationRequestedOrIsCanceled = cancellationToken.IsCancellationRequested || startup.IsCanceled;
        if (isCancellationRequestedOrIsCanceled)
        {
            this.startupCompleted.TrySetCanceled(cancellationToken);
        }
        else
        {
            this.startupCompleted.TrySetException(exception);
        }

        await this.GameContext;
        if (!this.IsDisposed)
        {
            Logger.Error(exception, "Guest game initialization failed");
            this.host.RequestStop(true);
        }
    }

    internal void LeaveGame() => this.host.RequestStop(false);

    private void InstallGameBindings()
    {
        this.sessionHooks.Add(new GuestGameLifetime(this));
        this.Levels.Start();
        this.Uploader.Start();

        new LevelMobPlacement().RegisterHooks(this.sessionHooks);
        this.sessionHooks.Add(new ReplicatedMobBehavior(this));
        PowerLifetime.Observe(this.sessionHooks);
        new ReplicatedAreas(this).RegisterHooks(this.sessionHooks);
        new ReplicaEquipment(hero => this.ClientWorld?.IsRemoteCombatHero(hero) == true)
            .RegisterHooks(this.sessionHooks);

        new GoldNuggetInteraction(this).RegisterHooks(this.sessionHooks);
        new GuestItemDropSuppression(this).RegisterHooks(this.sessionHooks);

        var particles = new HeroParticleEffects(this.localActions, this.origins);
        new HeroEquipmentActions(this.localActions, this.origins, this).RegisterHooks(this.actionHooks);
        new HeroSpriteEffects(this.localActions, this.origins, particles).RegisterHooks(this.actionHooks);
        particles.RegisterHooks(this.actionHooks);
        this.visuals.RegisterHooks(this.actionHooks);
        this.reports.RegisterHooks(this.actionHooks);
        this.actionHooks.Listen(this);

#if DEBUG
        this.sessionHooks.Add(new DebugHUD(this));
#endif
    }

    // Server-directed game operations
    internal async Task LoadInitialSaveOnceAsync(byte[] data)
    {
        await this.GameContext;
        ObjectDisposedException.ThrowIf(this.IsDisposed, this);
        await Task.Yield();
        this.gameLoader.guestSave.SetSave(data);
        var game = await this.gameLoader.LoadSavedGameAsync(this.stopToken);
        await this.GameContext;
        this.stopToken.ThrowIfCancellationRequested();
        this.initialGame = game;
        this.TryStartInitialWorld();
    }

    // Game events
    void IOnFrameUpdate.OnFrameUpdate(double dt)
    {
        if (!this.IsConnected)
        {
            return;
        }

        this.Clock.Tick();
        this.commandSender.Tick(this.SyncedTimeMs);

        if (this.CanTickWorld)
        {
            this.ClientWorld?.Tick(this.SyncedTimeMs);
        }
    }

    internal void StartNextWorld(dc.pr.Game game, int minimumEpochExclusive)
    {
        this.localActions.OnLevelEntered(game.hero);
        this.CreateAndStartWorld(game, minimumEpochExclusive);
    }

    // World ownership
    private void TryStartInitialWorld()
    {
        this.stopToken.ThrowIfCancellationRequested();
        var game = this.initialGame;
        if (!this.protocolValidated || game == null)
        {
            return;
        }

        var worldAlreadyStarted = this.ClientWorld != null || this.worldCreationCompleted != null;
        if (worldAlreadyStarted)
        {
            return;
        }

        if (this.Levels.TryStartInitialWorld(game))
        {
            this.initialWorldStarted.TrySetResult();
        }
    }

    internal void CreateAndStartWorld(dc.pr.Game game, int minimumEpochExclusive = -1)
    {
        ObjectDisposedException.ThrowIf(this.IsDisposed, this);
        var hasWorld = this.ClientWorld != null || this.worldCreationCompleted != null;
        var gameDiffersFromExpectedGame = game != Game;
        if (hasWorld || gameDiffersFromExpectedGame)
        {
            this.host.RequestStop(true);
            Logger.Error("World is null or Game was replaced");
            return;
        }

        this.worldCreationCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var world = new ClientWorld(this, this.LocalGuid, minimumEpochExclusive);
        this.stopToken.ThrowIfCancellationRequested();

        ObjectDisposedException.ThrowIf(this.IsDisposed, this);
        this.ClientWorld = world;
        world.BaselineApplied += this.Levels.OnBaselineApplied;
        this.Uploader.ResetLocalHeroState();

        this.stopToken.ThrowIfCancellationRequested();
        world.Start(enteredFromPreviousLevel: minimumEpochExclusive >= 0);
        this.stopToken.ThrowIfCancellationRequested();

        if (world.IsDisposed)
        {
            this.host.RequestStop(true);
            Logger.Error("Create World Error");
            return;
        }

        this.worldCreationCompleted.TrySetResult();
        this.worldCreationCompleted = null;
    }

    internal void ReleaseWorld()
    {
        var world = this.ClientWorld;
        if (world == null)
        {
            return;
        }

        var hasWorldReleaseCompleted = this.worldReleaseCompleted != null;
        if (hasWorldReleaseCompleted)
        {
            return;
        }

        var release = this.worldReleaseCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            world.BaselineApplied -= this.Levels.OnBaselineApplied;
            world.Dispose();
        }
        finally
        {
            this.ClientWorld = null;
            this.worldReleaseCompleted = null;
            release.TrySetResult();
        }
    }

    /// <summary>
    /// 仅由时间线交付的帧确认命令；普通推送与补发共用此入口。
    /// </summary>
    internal bool AcknowledgeCommand(HeroEventMessage message, CommandResultData result)
        => !this.IsDisposed && this.localActions.Commands.Acknowledge(message, result, this.LocalGuid);

    internal bool RecordHeroCommand<TData>(Hero hero, TData data) where TData : class
        => this.localActions.RecordCommand(hero, data);

    internal bool RecordHeroCommand<TData>(Hero hero, TData data, out long commandId) where TData : class
        => this.localActions.RecordCommand(hero, data, out commandId);

    internal bool IsLocalHero(Hero? hero) => hero != null && this.localActions.IsLocalHero(hero);
    internal Hero? LocalHero => this.localActions.LocalHero;

    internal void ObserveWorldEpoch(int epoch)
    {
        var cannotAcceptEpoch = this.IsDisposed || !this.Levels.TryAcceptWorldEpoch(epoch);
        if (cannotAcceptEpoch)
        {
            return;
        }
        this.Uploader.SetEpoch(epoch);
        this.localActions.ObserveEpoch(epoch);
    }

    internal void ObserveServerTime(long serverTimeMs) => this.Clock.ObserveServerTime(serverTimeMs);

    public async ValueTask DisposeAsync()
    {
        await this.GameContext;
        var channelShutdown = this.channel?.DisposeAsync() ?? this.serverStream.DisposeAsync();
        await this.Levels.DisposeAsync();
        await this.GameContext;

        Func<Task?>[] pendingOperations =
        [
            () => this.startupCompleted.Task,
            () => this.worldCreationCompleted?.Task,
            () => this.worldReleaseCompleted?.Task,
        ];
        const ConfigureAwaitOptions awaitOnGameThread =
            ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing;
        foreach (var pending in pendingOperations)
        {
            await (pending() ?? Task.CompletedTask).ConfigureAwait(awaitOnGameThread);
        }

        await this.GameContext;

        Action[] resources =
        [
            this.localActions.Dispose,
            this.actionHooks.Dispose,
            this.ReleaseWorld,
            this.sessionHooks.Dispose,
            this.gameLoader.Dispose
        ];
        foreach (var release in resources)
        {
            release();
        }

        await Task.WhenAll(
            this.Clock.CompleteAsync(),
            this.Uploader.DisposeAsync().AsTask(),
            this.commandSender.CompleteAsync()
        ).ConfigureAwait(awaitOnGameThread);

        await channelShutdown;
        await this.GameContext;
        this.Server = null;
        this.initialGame = null;
        this.channel = null;
    }

    private void OnServerDisconnected()
    {
        if (!this.IsDisposed)
        {
            this.host.RequestStop(true);
        }
    }
}
