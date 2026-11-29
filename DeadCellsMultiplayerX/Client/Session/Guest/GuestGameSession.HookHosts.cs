namespace DeadCellsMultiplayerX.Client.Session.Guest;

using dc.cine;
using dc.en;
using DeadCellsMultiplayerX.Client.Integration.Hooks;
using DeadCellsMultiplayerX.Client.Presentation.Combat;
using DeadCellsMultiplayerX.Client.World.Mobs.Behavior;
using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Engine.Adapters.Levels;
using Microsoft.VisualStudio.Threading;

internal sealed partial class GuestGameSession
{
    bool IGuestGameHookHost.IsStopping => this.IsDisposed;

    bool IGuestGameHookHost.IsInitialLoading => this.levelLifecycle.Phase == GuestLevelPhase.InitialLoading;

    string? IGuestGameHookHost.AuthorizedLevelId => this.serverTransitionTarget;

    async Task IGuestGameHookHost.SubmitLevelVote(string levelId)
    {
        await this.gameContext;
        ObjectDisposedException.ThrowIf(this.IsDisposed, this);
        ArgumentException.ThrowIfNullOrEmpty(levelId);

        if (this.levelLifecycle.Phase == GuestLevelPhase.Ready)
        {
            if (!this.levelLifecycle.TryBeginWaitingForServer(levelId, this.ClientWorld?.Epoch ?? -1, out var generation))
            {
                return;
            }
            this.levelVoteTask = null;
            var game = Game;
            if (game?.hero != null)
            {
                game.controller.manualLock = true;
                game.hero._targetable = false;
            }
            this.Logger.Information("Guest waiting for level selection: generation={Generation} vote={LevelId}", generation, levelId);
        }
        else if (this.levelLifecycle.Phase != GuestLevelPhase.WaitingForServer
            || !string.Equals(levelId, this.levelLifecycle.TargetLevelId, StringComparison.Ordinal))
        {
            return;
        }

        if (this.levelVoteTask == null || (this.levelVoteTask.IsCompleted && !this.levelVoteTask.IsCompletedSuccessfully))
        {
            this.levelVoteTask = this.Server.SubmitLevelVote(new LevelVote
            {
                PlyerID = this.LocalGuid,
                NextLevelID = levelId,
                LevelSelected = true,
                Epoch = this.levelLifecycle.MinimumEpochExclusive,
            });
        }
        await this.levelVoteTask;
    }

    (long Generation, dc.pr.Game Game)? IGuestGameHookHost.TryBeginLevelTransition(
        LevelTransition transition, string levelId)
    {
        var game = Game;
        if (this.IsDisposed || game == null || !this.levelLifecycle.TryBeginNativeTransition(
            levelId, this.ClientWorld?.Epoch ?? -1, transition, out var generation))
        {
            return null;
        }
        this.Logger.Information("Guest native level loading: generation={Generation} target={LevelId}", generation, levelId);
        this.ReleaseWorld();
        if (this.IsDisposed || this.levelLifecycle.Generation != generation)
        {
            return null;
        }
        return (generation, game);
    }

    void IGuestGameHookHost.OnLevelConstructed(
        long generation, LevelTransition transition, dc.pr.Game game, string levelId)
    {
        if (this.IsDisposed || this.levelLifecycle.Generation != generation || game != Game)
        {
            return;
        }

        this.ClearLevelEntrySubscription();
        this.levelEntrySubscription = new LevelEntrySubscription(transition,
            () => this.OnNativeLevelEntered(generation, transition, game, levelId));
    }

    void IGuestGameHookHost.Quit() => this.host.RequestStop(false);

    bool IGuestCombatHookHost.IsRemoteMob(Mob mob) => this.ClientWorld?.IsRemoteMob(mob) == true;

    bool IGuestCombatHookHost.IsApplyingServerAreaAffect => this.ClientWorld?.IsApplyingServerAreaAffect == true;

    GuestCombatPresentation IGuestCombatHookHost.Combat => this.Combat;

    ClientMobModifierRegistry? IGuestMobHookHost.MobModifiers => this.ClientWorld?.MobModifiers;

    bool IGuestMobHookHost.IsRemoteMob(Mob mob) => this.ClientWorld?.IsRemoteMob(mob) == true;

    bool IGuestMobHookHost.IsDeathSuppressed(Mob mob) => this.ClientWorld?.IsDeathSuppressed(mob) == true;

    GuestCombatPresentation IGuestMobHookHost.Combat => this.Combat;

    byte[]? IGuestSaveHookHost.SaveData => this.saveData;
}
