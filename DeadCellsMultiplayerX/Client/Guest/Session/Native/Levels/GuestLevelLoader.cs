namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels;

using dc.cine;
using dc.level;
using dc.pr;
using dc.tool;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World;
using DeadCellsMultiplayerX.Client.Integration.Events;
using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Items;
using DeadCellsMultiplayerX.Gameplay.Levels;
using HaxeProxy.Runtime;
using Microsoft.VisualStudio.Threading;
using ModCore.Events;
using ModCore.Utilities;
using Serilog;

internal sealed class GuestLevelLoader : System.IAsyncDisposable
{
    private readonly GuestGameSession session;
    private readonly GuestMobs mobs = new();
    private readonly ClientAreaAffectState areas;
    private readonly GoldNuggets gold;
    private readonly GuestLevelTransition lifecycle = new();
    private readonly HookGroup hooks = new();
    private static readonly ILogger logger = Log.ForContext<GuestLevelLoader>();
    private LevelEntrySubscription? levelEntrySubscription;
    private long worldGeneration;
    private Task? levelVoteTask;
    private AuthorizedTransition? authorizedTransition;

    private sealed record AuthorizedTransition(string LevelId, int FromEpoch);

    internal bool IsStopping => this.session.IsDisposed;
    internal int MinimumEpochExclusive => this.lifecycle.MinimumEpochExclusive;
    internal bool CanUploadFrames => !this.IsStopping && this.lifecycle.CanUploadFrames;
    internal bool CanRecordActions => !this.IsStopping && this.lifecycle.CanRecordActions;
    internal bool CanTickWorld => !this.IsStopping && this.lifecycle.CanTickWorld;

    internal bool CanAcceptWorldFramesForEpoch(int epoch) => !this.IsStopping && this.lifecycle.CanAcceptWorldFramesForEpoch(epoch);

    internal GuestLevelLoader(GuestGameSession session)
    {
        this.session = session;
        this.areas = new(session.Clock);
        this.gold = new(session);
        this.hooks.Subscribe(
            () => Hook__LevelTransition.__constructor__ += this.ConstructLevelTransition,
            () => Hook__LevelTransition.__constructor__ -= this.ConstructLevelTransition);
        this.hooks.Subscribe(
            () => Hook_Level.attachRoomLoots += this.AttachRoomLoots,
            () => Hook_Level.attachRoomLoots -= this.AttachRoomLoots);
    }

    private void AttachRoomLoots(Hook_Level.orig_attachRoomLoots orig, Level level)
    {
        if (this.session.IsDisposed)
        {
            orig(level);
            return;
        }

        using var placements = RoomEquipment.ExcludeShared(level.map);
        orig(level);
    }

    internal ClientWorld? World { get; private set; }

    internal void StartInitialWorld(Game game)
    {
        var generation = this.lifecycle.Generation;
        var levelId = game.curLevel.map.id.ToString();
        if (!this.lifecycle.TryCompleteInitialLoad(generation, levelId))
        {
            throw new InvalidOperationException("Unexpected initial level.");
        }

        this.worldGeneration = generation;
        this.StartWorld(game, -1);
    }

    internal void ReceiveWorldFrame(WorldFrame frame)
    {
        this.lifecycle.ObserveServerEpoch(frame.Epoch);
        this.World?.ReceiveWorldFrame(frame);
    }

    internal bool TryAcceptWorldEpoch(int epoch)
        => this.lifecycle.TryAcceptWorldEpoch(this.lifecycle.Generation, epoch);

    private void OnBaselineApplied(ClientWorld world, int epoch)
    {
        var cannotAcceptBaseline = this.session.IsDisposed || !ReferenceEquals(world, this.World) || world.IsDisposed
            || !this.lifecycle.TryCompleteBaseline(this.worldGeneration, epoch);
        if (cannotAcceptBaseline)
        {
            return;
        }

        logger.Information("Guest level ready: generation={Generation} epoch={Epoch} level={LevelId}",
            this.worldGeneration, epoch, this.lifecycle.TargetLevelId);
#if DEBUG
        DebugLauncher.OnBaseline(this.session, epoch);
#endif
    }

    /// <summary>Runs the native transition authorized by the server.</summary>
    internal void EnterServerLevel(LevelTransitionCommand command)
    {
        ObjectDisposedException.ThrowIf(this.session.IsDisposed, this);
        if (command == null || string.IsNullOrWhiteSpace(command.LevelId)
            || this.authorizedTransition != null
            || !this.lifecycle.TryAuthorizeServerTransition(
                command.FromEpoch, command.Epoch, this.World?.Epoch ?? -1))
        {
            logger.Debug("Ignoring stale or duplicate level command in {Phase}", this.lifecycle.Phase);
            return;
        }
        var authorization = new AuthorizedTransition(command.LevelId, command.FromEpoch);
        logger.Information("Entering next level: {LevelId}", authorization.LevelId);
        this.authorizedTransition = authorization;

        try
        {
            LevelTransition.Class.@goto.Invoke(authorization.LevelId.AsHaxeString());
        }
        finally
        {
            this.authorizedTransition = null;
        }
    }

    private void ConstructLevelTransition(Hook__LevelTransition.orig___constructor__ orig, LevelTransition self, dc.String mainId, LevelMap map, int? linkId, CPoint heroPosAfterBossRuneReload, Ref<bool> noLoadingData)
    {
        if (mainId is null || this.session.IsDisposed || this.lifecycle.Phase == GuestLevelPhase.InitialLoading)
        {
            orig(self, mainId, map, linkId, heroPosAfterBossRuneReload, noLoadingData);
            return;
        }

        var levelId = mainId.ToString() ?? string.Empty;
        if (this.authorizedTransition is not { } authorization)
        {
            _ = this.SubmitLevelVote(levelId);
            return;
        }

        var isAuthorizedLevel = string.Equals(levelId, authorization.LevelId, StringComparison.Ordinal);
        if (!isAuthorizedLevel)
        {
            logger.Warning("Ignoring unauthorized level: {LevelId}; expected {Authorized}", levelId, authorization.LevelId);
            return;
        }

        var context = this.TryBeginLevelTransition(self, authorization);
        if (context == null)
        {
            return;
        }

        orig(self, mainId, map, linkId, heroPosAfterBossRuneReload, noLoadingData);
        this.OnLevelConstructed(context.Value.Generation, self, context.Value.Game, authorization.LevelId);
    }

    internal async Task SubmitLevelVote(string levelId)
    {
        await this.session.GameContext;
        ObjectDisposedException.ThrowIf(this.session.IsDisposed, this);
        ArgumentException.ThrowIfNullOrEmpty(levelId);

        var isReadyToVote = this.lifecycle.Phase == GuestLevelPhase.Ready;
        if (isReadyToVote)
        {
            if (!this.lifecycle.TryBeginWaitingForServer(levelId, this.World?.Epoch ?? -1, out var generation))
            {
                return;
            }

            this.levelVoteTask = null;

            var game = Game.Class.ME;
            var hero = game.hero;

            if (hero != null && !hero.destroyed)
            {
                game.controller.manualLock = true;
                game.hero._targetable = false;
            }
            logger.Information("Guest waiting for level selection: generation={Generation} vote={LevelId}", generation, levelId);
        }
        else
        {
            var isVoteForDifferentTransition = this.lifecycle.Phase != GuestLevelPhase.WaitingForServer
            || !string.Equals(levelId, this.lifecycle.TargetLevelId, StringComparison.Ordinal);
            if (isVoteForDifferentTransition)
            {
                return;
            }
        }

        if (this.levelVoteTask == null || (this.levelVoteTask.IsCompleted && !this.levelVoteTask.IsCompletedSuccessfully))
        {
            this.levelVoteTask = this.session.Server.SubmitLevelVote(new LevelVote
            {
                PlyerID = this.session.LocalGuid,
                NextLevelID = levelId,
                LevelSelected = true,
                Epoch = this.lifecycle.MinimumEpochExclusive,
            });
        }
        await this.levelVoteTask;
    }

    private (long Generation, Game Game)? TryBeginLevelTransition(
        LevelTransition transition, AuthorizedTransition authorization)
    {
        var game = Game.Class.ME;
        var matchesSourceEpoch = this.World?.Epoch == authorization.FromEpoch;
        if (this.session.IsDisposed || !matchesSourceEpoch
            || !this.lifecycle.TryBeginNativeTransition(authorization.LevelId, authorization.FromEpoch, transition, out var generation))
        {
            return null;
        }
        logger.Information("Guest native level loading: generation={Generation} target={LevelId}", generation, authorization.LevelId);
        this.ReleaseWorld();
        var didTransitionChangeDuringRelease = this.session.IsDisposed || this.lifecycle.Generation != generation;
        if (didTransitionChangeDuringRelease)
        {
            return null;
        }
        return (generation, game);
    }

    private void OnLevelConstructed(
        long generation, LevelTransition transition, Game game, string levelId)
    {
        var isConstructedLevelOutdated = this.session.IsDisposed || this.lifecycle.Generation != generation || game != Game.Class.ME;
        if (isConstructedLevelOutdated)
        {
            return;
        }

        this.ClearLevelEntrySubscription();
        this.levelEntrySubscription = new LevelEntrySubscription(transition,
            () => this.OnNativeLevelEntered(generation, transition, game, levelId));
    }

    private void OnNativeLevelEntered(long generation, LevelTransition transition, Game game, string levelId)
    {
        var isNativeEntryInvalid = this.session.IsDisposed || generation != this.lifecycle.Generation
            || !this.lifecycle.TryCompleteNativeLoad(generation, transition, levelId);
        if (isNativeEntryInvalid)
        {
            return;
        }
        this.ClearLevelEntrySubscription();
        logger.Information("Guest native level entered: generation={Generation} target={LevelId}", generation, levelId);
        this.worldGeneration = generation;
        try
        {
            this.StartWorld(game, this.lifecycle.MinimumEpochExclusive);
        }
        catch (Exception error)
        {
            logger.Error(error, "Unable to enter guest level {LevelId}", levelId);
            this.session.LeaveGame();
        }
    }

    private void StartWorld(Game game, int previousEpoch)
    {
        ObjectDisposedException.ThrowIf(this.session.IsDisposed, this);
        var invalidEntry = this.World != null || game != Game.Class.ME;
        if (invalidEntry)
        {
            throw new InvalidOperationException("The active game changed during level entry.");
        }

        var world = new ClientWorld(this.session, this.areas, this.gold, previousEpoch);
        this.World = world;
        world.BaselineApplied += this.OnBaselineApplied;
        EventSystem.BroadcastEvent<IOnGuestLevelEntered, GuestLevelLoader>(this);
        ObjectDisposedException.ThrowIf(this.session.IsDisposed, this);
        world.Start(enteredFromPreviousLevel: previousEpoch >= 0);
        ObjectDisposedException.ThrowIf(world.IsDisposed, world);
    }

    private void ReleaseWorld()
    {
        var world = this.World;
        if (world == null)
        {
            return;
        }

        world.BaselineApplied -= this.OnBaselineApplied;
        world.Dispose();
        this.World = null;
        this.areas.Reset();
        this.gold.Reset();
    }

    public async ValueTask DisposeAsync()
    {
        this.lifecycle.Stop();
        this.hooks.Dispose();
        this.ClearLevelEntrySubscription();

        this.ReleaseWorld();
        this.areas.Dispose();
        this.gold.Dispose();
        this.mobs.Dispose();

        var vote = this.levelVoteTask;
        this.levelVoteTask = null;
        if (vote != null)
        {
            await vote.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private void ClearLevelEntrySubscription()
    {
        var entry = this.levelEntrySubscription;
        this.levelEntrySubscription = null;
        entry?.Dispose();
    }
}
