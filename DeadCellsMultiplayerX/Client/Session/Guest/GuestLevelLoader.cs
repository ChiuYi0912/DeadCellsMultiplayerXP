namespace DeadCellsMultiplayerX.Client.Session.Guest;

using dc.cine;
using dc.level;
using dc.tool;
using DeadCellsMultiplayerX.Client.World;
using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Levels;
using HaxeProxy.Runtime;
using Microsoft.VisualStudio.Threading;
using ModCore.Utilities;
using Serilog;

internal sealed class GuestLevelLoader(GuestGameSession session) : System.IAsyncDisposable
{
    private readonly GuestLevelTransition lifecycle = new();
    private readonly HookGroup hooks = new();
    private static readonly ILogger logger = Log.ForContext<GuestLevelLoader>();
    private LevelEntrySubscription? levelEntrySubscription;
    private long worldGeneration;
    private Task? levelVoteTask;
    private AuthorizedTransition? authorizedTransition;

    private sealed record AuthorizedTransition(string LevelId, int FromEpoch);

    internal bool CanUploadFrames => this.lifecycle.CanUploadFrames;
    internal bool CanRecordActions => this.lifecycle.CanRecordActions;
    internal bool CanTickWorld => this.lifecycle.CanTickWorld;

    internal bool CanAcceptWorldFramesForEpoch(int epoch) => this.lifecycle.CanAcceptWorldFramesForEpoch(epoch);

    internal void Start() => this.hooks.Subscribe(
        () => Hook__LevelTransition.__constructor__ += this.ConstructLevelTransition,
        () => Hook__LevelTransition.__constructor__ -= this.ConstructLevelTransition
    );

    internal bool TryStartInitialWorld(dc.pr.Game game)
    {
        var generation = this.lifecycle.Generation;
        var levelId = game.curLevel.map.id.ToString();
        if (!this.lifecycle.TryCompleteInitialLoad(generation, levelId))
        {
            return false;
        }

        this.worldGeneration = generation;
        session.CreateAndStartWorld(game);
        return true;
    }

    internal void ObserveServerEpoch(int epoch) => this.lifecycle.ObserveServerEpoch(epoch);

    internal bool TryAcceptWorldEpoch(int epoch)
        => this.lifecycle.TryAcceptWorldEpoch(this.lifecycle.Generation, epoch);

    internal void OnBaselineApplied(ClientWorld world, int epoch)
    {
        var cannotAcceptBaseline = session.IsDisposed || !ReferenceEquals(world, session.ClientWorld) || world.IsDisposed
            || !this.lifecycle.TryCompleteBaseline(this.worldGeneration, epoch);
        if (cannotAcceptBaseline)
        {
            return;
        }

        logger.Information("Guest level ready: generation={Generation} epoch={Epoch} level={LevelId}",
            this.worldGeneration, epoch, this.lifecycle.TargetLevelId);
#if DEBUG
        DebugLauncher.OnBaseline(session, epoch);
#endif
    }

    /// <summary>Runs the native transition authorized by the server.</summary>
    internal void EnterServerLevel(LevelTransitionCommand command)
    {
        ObjectDisposedException.ThrowIf(session.IsDisposed, this);
        if (command == null || string.IsNullOrWhiteSpace(command.LevelId)
            || this.authorizedTransition != null
            || !this.lifecycle.TryAuthorizeServerTransition(
                command.FromEpoch, command.Epoch, session.ClientWorld?.Epoch ?? -1))
        {
            logger.Debug("Ignoring stale or duplicate level command in {Phase}", this.lifecycle.Phase);
            return;
        }
        var authorization = new AuthorizedTransition(command.LevelId, command.FromEpoch);
        logger.Information("Entering next level: {LevelId}", authorization.LevelId);
        this.authorizedTransition = authorization;

        LevelTransition.Class.@goto.Invoke(authorization.LevelId.AsHaxeString());

        this.authorizedTransition = null;
    }

    private void ConstructLevelTransition(Hook__LevelTransition.orig___constructor__ orig, LevelTransition self, dc.String mainId, LevelMap map, int? linkId, CPoint heroPosAfterBossRuneReload, Ref<bool> noLoadingData)
    {
        if (mainId is null || session.IsDisposed || this.lifecycle.Phase == GuestLevelPhase.InitialLoading)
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
        await session.GameContext;
        ObjectDisposedException.ThrowIf(session.IsDisposed, this);
        ArgumentException.ThrowIfNullOrEmpty(levelId);

        var isReadyToVote = this.lifecycle.Phase == GuestLevelPhase.Ready;
        if (isReadyToVote)
        {
            if (!this.lifecycle.TryBeginWaitingForServer(levelId, session.ClientWorld?.Epoch ?? -1, out var generation))
            {
                return;
            }

            this.levelVoteTask = null;

            var game = GuestGameSession.Game;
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
            this.levelVoteTask = session.Server.SubmitLevelVote(new LevelVote
            {
                PlyerID = session.LocalGuid,
                NextLevelID = levelId,
                LevelSelected = true,
                Epoch = this.lifecycle.MinimumEpochExclusive,
            });
        }
        await this.levelVoteTask;
    }

    private (long Generation, dc.pr.Game Game)? TryBeginLevelTransition(
        LevelTransition transition, AuthorizedTransition authorization)
    {
        var game = GuestGameSession.Game;
        var matchesSourceEpoch = session.ClientWorld?.Epoch == authorization.FromEpoch;
        if (session.IsDisposed || !matchesSourceEpoch
            || !this.lifecycle.TryBeginNativeTransition(authorization.LevelId, authorization.FromEpoch, transition, out var generation))
        {
            return null;
        }
        logger.Information("Guest native level loading: generation={Generation} target={LevelId}", generation, authorization.LevelId);
        session.ReleaseWorld();
        var didTransitionChangeDuringRelease = session.IsDisposed || this.lifecycle.Generation != generation;
        if (didTransitionChangeDuringRelease)
        {
            return null;
        }
        return (generation, game);
    }

    private void OnLevelConstructed(
        long generation, LevelTransition transition, dc.pr.Game game, string levelId)
    {
        var isConstructedLevelOutdated = session.IsDisposed || this.lifecycle.Generation != generation || game != GuestGameSession.Game;
        if (isConstructedLevelOutdated)
        {
            return;
        }

        this.ClearLevelEntrySubscription();
        this.levelEntrySubscription = new LevelEntrySubscription(transition,
            () => this.OnNativeLevelEntered(generation, transition, game, levelId));
    }

    private void OnNativeLevelEntered(long generation, LevelTransition transition, dc.pr.Game game, string levelId)
    {
        var isNativeEntryInvalid = session.IsDisposed || generation != this.lifecycle.Generation
            || !this.lifecycle.TryCompleteNativeLoad(generation, transition, levelId);
        if (isNativeEntryInvalid)
        {
            return;
        }
        this.ClearLevelEntrySubscription();
        logger.Information("Guest native level entered: generation={Generation} target={LevelId}", generation, levelId);
        this.worldGeneration = generation;
        session.StartNextWorld(game, this.lifecycle.MinimumEpochExclusive);
    }

    public async ValueTask DisposeAsync()
    {
        this.lifecycle.Stop();
        this.hooks.Dispose();
        this.ClearLevelEntrySubscription();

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
