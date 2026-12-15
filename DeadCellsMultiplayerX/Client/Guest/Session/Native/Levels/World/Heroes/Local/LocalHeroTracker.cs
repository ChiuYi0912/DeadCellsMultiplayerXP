namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Heroes.Local;

using dc.en;
using dc.pr;
using DeadCellsMultiplayerX.Client.Integration.Events;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using ModCore.Events;

/// <summary>Owns local hero event subscriptions and coordinates observation before game-rule repair.</summary>
internal sealed class LocalHeroTracker :
DisposableEventReceiver,
IOnLocalHeroInitDone,
IOnLocalHeroPostUpdate
{
    private readonly GuestLevelLoader levels;
#if DEBUG
    private string lastLevelSignature = string.Empty;
#endif
    public LocalHeroState State { get; } = new();

    public LocalHeroTracker(GuestLevelLoader levels)
    {
        this.levels = levels;
        var game = Game.Class.ME;
        this.State.Capture(game, game?.hero, allowLevelFallback: true);
    }

    internal static void RegisterPostUpdate(HookGroup hooks)
        => hooks.Subscribe(
            () => Hook_Hero.postUpdate += PublishPostUpdate,
            () => Hook_Hero.postUpdate -= PublishPostUpdate);

    private static void PublishPostUpdate(Hook_Hero.orig_postUpdate orig, Hero hero)
    {
        orig(hero);
        EventSystem.BroadcastEvent<IOnLocalHeroPostUpdate, Hero>(hero);
    }

    void IOnLocalHeroInitDone.OnHeroInitDone(Hero hero)
    {
        var game = Game.Class.ME;
        var cannotHeroInitDone = this.IsDisposed || game == null || !ReferenceEquals(hero, game.hero);
        if (cannotHeroInitDone)
        {
            return;
        }
        this.State.Capture(game, hero, allowLevelFallback: true);
    }

    void IOnLocalHeroPostUpdate.OnPostUpdate(Hero hero)
    {
        var game = Game.Class.ME;
        var cannotPostUpdate = this.IsDisposed || game == null || !ReferenceEquals(hero, game.hero);
        if (cannotPostUpdate)
        {
            return;
        }
        this.State.Capture(game, hero, allowLevelFallback: false);
#if DEBUG
        var signature = $"{this.State.CurrentLevelId}#{this.State.SubLevelIndex}";
        var signatureDiffersFromLastLevelSignature = signature != this.lastLevelSignature;
        if (signatureDiffersFromLastLevelSignature)
        {
            this.lastLevelSignature = signature;
            this.Logger.Information("Local level: {LevelId}#{SubLevelIndex} inSubLevel={InSubLevel}",
                this.State.CurrentLevelId, this.State.SubLevelIndex, this.State.InSubLevel);
        }
#endif
        if (!this.IsDisposed && ReferenceEquals(game, Game.Class.ME) && ReferenceEquals(hero, game.hero))
        {
            this.RepairTeamAndTargetability(game, hero);
        }
    }

    private void RepairTeamAndTargetability(Game game, Hero hero)
    {
        if (hero.destroyed)
        {
            return;
        }
        var team = game.curLevel?.teamHero;
        if (team != null)
        {
            var teamDiffersFromExpectedTeam = hero._team != team;
            if (teamDiffersFromExpectedTeam)
            {
                hero._team = team;
            }
            var found = false;
            var members = team.members;
            if (members != null)
            {
                for (var i = 0; i < members.length; i++)
                {
                    if (ReferenceEquals(members.getDyn(i), hero))
                    {
                        found = true;
                        break;
                    }
                }
            }
            if (!found)
            {
                team.addMember(hero);
            }
        }
        var canRestoreHeroTargetability = !hero._targetable && hero.life > 0 && !game.hasCinematic() && !game.paused
            && this.levels.CanRecordActions && ReferenceEquals(hero, Game.Class.ME?.hero);
        if (canRestoreHeroTargetability)
        {
            hero.set_targetable(true);
        }
    }
}
