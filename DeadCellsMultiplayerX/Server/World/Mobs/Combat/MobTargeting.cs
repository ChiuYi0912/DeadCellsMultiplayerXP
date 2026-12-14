namespace DeadCellsMultiplayerX.Server.World.Mobs.Combat;

using dc;
using dc.en;
using dc.en.hero;
using dc.en.mob.boss;
using dc.libs;
using dc.pr;
using dc.tool.skill;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Heroes;
using DeadCellsMultiplayerX.Server.World.Actors;
using DeadCellsMultiplayerX.Server.World.Heroes;
using HaxeProxy.Runtime;

/// <summary>Runs native Mob updates and Boss attacks in the selected Hero context.</summary>
internal sealed class MobTargeting : ServerActorComponent
{
    private readonly ServerHeroRoster heroes;
    private readonly ServerMobThreat threat;
    private readonly Func<Game?> gameProvider;
    private readonly HookGroup hooks = new();
    private readonly Dictionary<nint, BossCastTarget> impaleTargets = [];
    private (Mob Mob, HeroContextScope Scope, bool ArenaTarget, bool FollowThreat, BossCastTarget? ImpaleTarget)? mobUpdate;
    private int epoch;

    private readonly record struct BossCastTarget(nint Mob, string Owner, int Generation, nint Level, nint Hero, int Epoch);

    public MobTargeting(ServerHeroRoster heroes, ServerMobThreat threat, Func<Game?> gameProvider)
    {
        this.heroes = heroes;
        this.threat = threat;
        this.gameProvider = gameProvider;
        this.hooks.Subscribe(
            () => this.threat.ThreatUpdated += this.OnThreatUpdated,
            () => this.threat.ThreatUpdated -= this.OnThreatUpdated);
        this.hooks.Subscribe(
            () => this.threat.SelectingTarget += this.OnSelectingTarget,
            () => this.threat.SelectingTarget -= this.OnSelectingTarget);
    }

    private void OnThreatUpdated(Mob mob)
    {
        if (!this.IsDisposed && this.mobUpdate is { FollowThreat: true } update)
        {
            var hashlinkPointerMatchesExpectedHashlinkPointer = update.Mob.HashlinkPointer == mob.HashlinkPointer;
            if (hashlinkPointerMatchesExpectedHashlinkPointer)
            {
                // Native fixedUpdate can read game.hero immediately after selecting a new target.
                update.Scope.SetHero(update.ArenaTarget ? this.threat.ResolveBossTarget(mob)?.Hero : this.ResolveMobHero(mob));
            }
        }
    }

    private void OnSelectingTarget(Mob mob, Hero? target)
    {
        if (this.mobUpdate is { FollowThreat: true } update)
        {
            var isMatchingMobUpdate = update.Mob.HashlinkPointer == mob.HashlinkPointer;
            if (isMatchingMobUpdate)
            {
                update.Scope.SetHero(target);
            }
        }
    }

    public void RunAsMobHero(Mob mob, Action body)
    {
        var mobUpdateIsMissing = this.mobUpdate == null;
        if (mobUpdateIsMissing)
        {
            this.RunAsHero(this.ResolveMobHero(mob), body);
            return;
        }
        this.RunMobWithViewport(mob, body);
    }

    public void RunMobWithViewport(Mob mob, Action body)
    {
        var update = this.mobUpdate;
        if (update.HasValue)
        {
            var isDeferredUpdateForMob = update.Value.Mob.HashlinkPointer == mob.HashlinkPointer;
            if (isDeferredUpdateForMob)
            {
                var active = update.Value;
                if (active.ArenaTarget)
                {
                    using var viewport = active.Scope.FitViewportForMob();
                    body();
                }
                else
                {
                    body();
                }
                return;
            }
        }
        this.RunMobUpdate(mob, this.ResolveMobHero(mob), body, arenaTarget: false);
    }

    public void RunBossUpdate(Mob mob, Action body)
    {
        var active = this.mobUpdate;
        var isDisposedOrActive = this.IsDisposed || this.heroes.NativeHero == null
            || (active.HasValue && active.Value.Mob.HashlinkPointer == mob.HashlinkPointer
                && (active.Value.ArenaTarget || !active.Value.FollowThreat));
        if (isDisposedOrActive)
        {
            body();
            return;
        }
        this.RunMobUpdate(mob, this.threat.ResolveBossTarget(mob)?.Hero, body, arenaTarget: true);
    }

    public void RunBossAttack(Mob mob, Action body)
    {
        var isMobContextUnavailable = this.IsDisposed || this.heroes.NativeHero == null || mob._level?.game == null;
        if (isMobContextUnavailable)
        {
            body();
            return;
        }
        var target = this.threat.ResolveBossTarget(mob);
        if (target != null)
        {
            this.RunMobUpdate(mob, target.Hero, body, arenaTarget: false, followThreat: false);
        }
    }

    public bool PrepareImpale(Mob mob, OldMobSkill skill, Func<Entity?, bool> prepare)
    {
        var isViewportContextUnavailable = this.IsDisposed || this.heroes.NativeHero == null || mob._level?.game == null;
        if (isViewportContextUnavailable)
        {
            return prepare(null);
        }
        var target = this.threat.ResolveBossTarget(mob);
        var level = target == null ? null : mob._level;
        if (target == null || level == null)
        {
            return false;
        }

        var cast = new BossCastTarget(mob.HashlinkPointer, target.OwnerGuid, target.HeroGeneration,
            level.HashlinkPointer, target.Hero.HashlinkPointer, this.epoch);
        var prepared = false;
        this.RunMobUpdate(mob, target.Hero, () => prepared = prepare(target.Hero),
            arenaTarget: false, followThreat: false, impaleTarget: cast);
        var preparedAndChargeFIsPositive = prepared && !this.IsDisposed && this.epoch == cast.Epoch && !mob.destroyed && !skill.destroyed
            && skill.chargeF > 0;
        if (preparedAndChargeFIsPositive)
        {
            this.impaleTargets[skill.HashlinkPointer] = cast;
        }
        return prepared;
    }

    public void UpdateImpale(OldMobSkill skill, Action update)
    {
        if (!this.impaleTargets.TryGetValue(skill.HashlinkPointer, out var cast))
        {
            update();
            return;
        }

        try
        {
            var mob = skill.owner as Mob;
            var target = mob == null ? null : this.ResolveCastTarget(mob, cast);
            if (mob != null && target != null)
            {
                this.RunMobUpdate(mob, target.Hero, update, arenaTarget: false, followThreat: false, impaleTarget: cast);
            }
            else
            {
                var notDestroyedAndChargeFIsPositiveAtThisPoint = !skill.destroyed && skill.chargeF > 0;
                if (notDestroyedAndChargeFIsPositiveAtThisPoint)
                {
                    skill.interrupt();
                }
            }
        }
        finally
        {
            var destroyedOrChargeFIsNonpositive = skill.destroyed || skill.chargeF <= 0;
            if (destroyedOrChargeFIsNonpositive)
            {
                this.ForgetImpale(skill);
            }
        }
    }

    public HlAction BindImpaleDelay(Delayer delayer, HlAction callback)
    {
        var update = this.mobUpdate;
        var mob = update?.Mob;
        var impaleTarget = update?.ImpaleTarget;
        if (mob == null || !impaleTarget.HasValue)
        {
            return callback;
        }

        var isDifferentDelayer = mob.delayer?.HashlinkPointer != delayer.HashlinkPointer;
        if (isDifferentDelayer)
        {
            return callback;
        }

        var cast = impaleTarget.Value;
        return new HlAction(() =>
        {
            var target = this.ResolveCastTarget(mob, cast);
            if (target != null)
            {
                this.RunMobUpdate(mob, target.Hero, () => callback.Invoke(), arenaTarget: false, followThreat: false);
            }
        });
    }

    private ServerHero? ResolveCastTarget(Mob mob, BossCastTarget cast)
        => !this.IsDisposed && this.epoch == cast.Epoch && mob.HashlinkPointer == cast.Mob && !mob.destroyed && mob.life > 0
            && mob._level?.HashlinkPointer == cast.Level && this.heroes.TryGet(cast.Owner, out var target)
            && target.HeroGeneration == cast.Generation && target.Hero.HashlinkPointer == cast.Hero
            && ServerMobThreat.IsValidTarget(mob, target) ? target : null;

    public void ForgetImpale(OldMobSkill skill) => this.impaleTargets.Remove(skill.HashlinkPointer);

    public void ForgetMob(Mob mob)
    {
        this.threat.ForgetMob(mob);
        var mobDoesNotMatch = mob is not MamaTick;
        if (mobDoesNotMatch)
        {
            return;
        }
        foreach (var (key, cast) in this.impaleTargets)
        {
            var mobMatchesHashlinkPointer = cast.Mob == mob.HashlinkPointer;
            if (mobMatchesHashlinkPointer)
            {
                this.impaleTargets.Remove(key);
            }
        }
    }

    private void RunMobUpdate(Mob mob, Hero? hero, Action body, bool arenaTarget, bool followThreat = true,
        BossCastTarget? impaleTarget = null)
    {
        var game = this.IsDisposed ? null : mob._level?.game;
        if (game == null)
        {
            body();
            return;
        }

        using var scope = HeroContextScope.EnterMobUpdate(game, hero, this.heroes.NativeHero,
            adjustViewport: !arenaTarget && followThreat);
        var previous = this.mobUpdate;
        this.mobUpdate = (mob, scope, arenaTarget, followThreat, impaleTarget);
        try
        {
            this.RunNative(body, hero);
        }
        finally
        {
            this.mobUpdate = previous;
        }
    }

    internal (Game? Game, Hero? Hero) ResolveMobHeroContext(Mob mob)
        => (mob._level?.game ?? this.gameProvider(), this.ResolveMobHero(mob));

    public void RunAsHero(Hero? hero, Action body)
    {
        var game = this.gameProvider();
        var gameIsMissingNow = game == null;
        if (gameIsMissingNow)
        {
            body();
            return;
        }

        using var scope = HeroContextScope.Enter(game, hero);
        this.RunNative(body, hero);
    }

    private void RunNative(Action body, Hero? hero)
    {
        try
        {
            body();
        }
        catch (Exception ex)
        {
            this.Logger.Warning(ex, "Mob hero-context failed: hero={Hero}", hero?.type);
        }
    }

    internal void MeasureMobDamage(Mob mob, Entity? source, Action apply)
        => this.threat.MeasureMobDamage(mob, source, apply);

    internal bool TryGetTargetHero(Mob mob, Entity? entity, out ServerHero hero)
        => this.threat.TryGetTargetHero(mob, entity, out hero);


    private Beheaded? ResolveMobHero(Mob mob)
    {
        if (!mob.destroyed && this.TryGetTargetHero(mob, mob.aTarget ?? mob.nemesisTarget, out var hero))
        {
            return hero.Hero;
        }
        return null;
    }

    protected override void OnBeginEpoch(int epoch)
    {
        this.epoch = epoch;
        this.impaleTargets.Clear();
    }

    protected override void MyDispose()
    {
        this.hooks.Dispose();
        this.impaleTargets.Clear();
    }
}
