namespace DeadCellsMultiplayerX.Client.Session.Guest;

using dc.cine;
using dc.en;
using DeadCellsMultiplayerX.Client.Integration.Hooks;
using DeadCellsMultiplayerX.Client.Presentation.Combat;
using DeadCellsMultiplayerX.Client.World.Mobs.Behavior;

internal sealed partial class GuestGameSession
{
    bool IGuestGameHookHost.IsStopping => this.IsDisposed;

    bool IGuestGameHookHost.IsInitialLoading => this.levelLifecycle.Phase == GuestLevelPhase.InitialLoading;

    string? IGuestGameHookHost.AuthorizedLevelId => this.serverTransitionTarget;

    Task IGuestGameHookHost.SubmitLevelVote(string levelId) => this.SubmitLevelVote(levelId);

    (long Generation, dc.pr.Game Game)? IGuestGameHookHost.TryBeginLevelTransition(
        LevelTransition transition, string levelId)
        => this.TryBeginNativeLevelTransition(transition, levelId);

    void IGuestGameHookHost.OnLevelConstructed(
        long generation, LevelTransition transition, dc.pr.Game game, string levelId)
        => this.OnNativeLevelConstructed(generation, transition, game, levelId);

    void IGuestGameHookHost.Quit() => this.requestStop(false);

    bool IGuestCombatHookHost.IsRemoteMob(Mob mob) => this.ClientWorld?.IsRemoteMob(mob) == true;

    bool IGuestCombatHookHost.IsApplyingServerAreaAffect => this.ClientWorld?.IsApplyingServerAreaAffect == true;

    GuestCombatPresentation IGuestCombatHookHost.Combat => this.Combat;

    ClientMobModifierRegistry? IGuestMobHookHost.MobModifiers => this.ClientWorld?.MobModifiers;

    bool IGuestMobHookHost.IsRemoteMob(Mob mob) => this.ClientWorld?.IsRemoteMob(mob) == true;

    bool IGuestMobHookHost.IsDeathSuppressed(Mob mob) => this.ClientWorld?.IsDeathSuppressed(mob) == true;

    GuestCombatPresentation IGuestMobHookHost.Combat => this.Combat;

    byte[]? IGuestSaveHookHost.SaveData => this.saveData;
}