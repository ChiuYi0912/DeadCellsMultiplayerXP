namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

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
    private readonly Func<Hero, bool> canRepairHeroTargetability;
#if DEBUG
    private string lastLevelSignature = string.Empty;
#endif
    public LocalHeroState State { get; } = new();

    public LocalHeroTracker(Func<Hero, bool> canRepairHeroTargetability)
    {
        this.canRepairHeroTargetability = canRepairHeroTargetability
            ?? throw new ArgumentNullException(nameof(canRepairHeroTargetability));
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
            LocalHeroGameRules.RepairTeamAndTargetability(game, hero, this.canRepairHeroTargetability);
        }
    }
}
