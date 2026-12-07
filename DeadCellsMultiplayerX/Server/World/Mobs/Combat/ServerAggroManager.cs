namespace DeadCellsMultiplayerX.Server.World.Mobs.Combat;

using dc;
using dc.en;
using dc.en.hero;
using dc.en.mob;
using dc.en.mob.boss;
using dc.en.mob.boss.giant;
using dc.libs;
using dc.pr;
using dc.tool.skill;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Server.World.Actors;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using HaxeProxy.Runtime;

/// <summary>Validates server Ghost targets and keeps the native Mob update in its current Hero context.</summary>
internal sealed class ServerAggroManager : ServerActorComponent
{
    private const long TargetCheckIntervalMs = 100;
    private readonly ServerHeroManager heroes;
    private readonly ServerEntityRegistry mobs;
    private readonly Func<Game?> gameProvider;
    private readonly HookGroup hooks = new();
    private readonly Dictionary<nint, BossCastTarget> impaleTargets = new();
    private (Mob Mob, HeroContextScope Scope, bool ArenaTarget, bool FollowThreat, BossCastTarget? ImpaleTarget)? mobUpdate;
    private int epoch;
    private long nextTargetCheckMs;

    private readonly record struct BossCastTarget(nint Mob, string Owner, int Generation, nint Level, nint Hero, int Epoch);

    public ServerAggroManager(ServerHeroManager heroes, ServerEntityRegistry mobs, Func<Game?> gameProvider)
    {
        this.heroes = heroes;
        this.mobs = mobs;
        this.gameProvider = gameProvider;
        this.heroes.CombatTargetInvalidated += this.OnCombatTargetInvalidated;
        this.hooks.Subscribe(
            () => Hook_Mob.updateThreat += this.Hook_Mob_updateThreat,
            () => Hook_Mob.updateThreat -= this.Hook_Mob_updateThreat);
        this.hooks.Subscribe(
            () => Hook_Mob.setNemesisTarget += this.Hook_Mob_setNemesisTarget,
            () => Hook_Mob.setNemesisTarget -= this.Hook_Mob_setNemesisTarget);
    }

    private void Hook_Mob_updateThreat(Hook_Mob.orig_updateThreat orig, Mob self)
    {
        orig(self);
        if (this.IsDisposed)
        {
            return;
        }

        this.ValidateCurrentTargets(self);
        if (!this.IsDisposed && this.mobUpdate is { FollowThreat: true } update
            && update.Mob.HashlinkPointer == self.HashlinkPointer)
        {
            // Native fixedUpdate can read game.hero immediately after selecting a new target.
            update.Scope.SetHero(update.ArenaTarget ? this.ResolveBossTarget(self)?.Hero : this.ResolveMobHero(self));
        }
    }

    private void Hook_Mob_setNemesisTarget(Hook_Mob.orig_setNemesisTarget orig, Mob self, Entity? target)
    {
        if (this.IsDisposed || target == null || !this.IsInvalidTarget(self, target))
        {
            orig(self, target);
        }
    }

    public void RunAsMobHero(Mob mob, Action body)
    {
        if (this.mobUpdate == null)
        {
            this.RunAsHero(this.ResolveMobHero(mob), body);
            return;
        }
        this.RunMobWithViewport(mob, body);
    }

    public void RunMobWithViewport(Mob mob, Action body)
    {
        if (this.mobUpdate is { } active && active.Mob.HashlinkPointer == mob.HashlinkPointer)
        {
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
        this.RunMobUpdate(mob, this.ResolveMobHero(mob), body, arenaTarget: false);
    }

    public void RunBossUpdate(Mob mob, Action body)
    {
        if (this.IsDisposed || this.heroes.NativeHero == null
            || (this.mobUpdate is { } active && active.Mob.HashlinkPointer == mob.HashlinkPointer
                && (active.ArenaTarget || !active.FollowThreat)))
        {
            body();
            return;
        }
        this.RunMobUpdate(mob, this.ResolveBossTarget(mob)?.Hero, body, arenaTarget: true);
    }

    public void RunBossAttack(Mob mob, Action body)
    {
        if (this.IsDisposed || this.heroes.NativeHero == null || mob._level?.game == null)
        {
            body();
            return;
        }
        if (this.ResolveBossTarget(mob) is { } target)
        {
            this.RunMobUpdate(mob, target.Hero, body, arenaTarget: false, followThreat: false);
        }
    }

    public bool PrepareImpale(Mob mob, OldMobSkill skill, Func<Entity?, bool> prepare)
    {
        if (this.IsDisposed || this.heroes.NativeHero == null || mob._level?.game == null)
        {
            return prepare(null);
        }
        if (this.ResolveBossTarget(mob) is not { } target || mob._level is not { } level)
        {
            return false;
        }

        var cast = new BossCastTarget(mob.HashlinkPointer, target.OwnerGuid, target.HeroGeneration,
            level.HashlinkPointer, target.Hero.HashlinkPointer, this.epoch);
        var prepared = false;
        this.RunMobUpdate(mob, target.Hero, () => prepared = prepare(target.Hero),
            arenaTarget: false, followThreat: false, impaleTarget: cast);
        if (prepared && !this.IsDisposed && this.epoch == cast.Epoch && !mob.destroyed && !skill.destroyed
            && skill.chargeF > 0)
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
            if (skill.owner is Mob mob && this.ResolveCastTarget(mob, cast) is { } target)
            {
                this.RunMobUpdate(mob, target.Hero, update, arenaTarget: false, followThreat: false, impaleTarget: cast);
            }
            else if (!skill.destroyed && skill.chargeF > 0)
            {
                skill.interrupt();
            }
        }
        finally
        {
            if (skill.destroyed || skill.chargeF <= 0)
            {
                this.ForgetImpale(skill);
            }
        }
    }

    public HlAction BindImpaleDelay(Delayer delayer, HlAction callback)
    {
        if (this.mobUpdate is not { Mob: var mob, ImpaleTarget: { } cast }
            || mob.delayer?.HashlinkPointer != delayer.HashlinkPointer)
        {
            return callback;
        }

        return new HlAction(() =>
        {
            if (this.ResolveCastTarget(mob, cast) is { } target)
            {
                this.RunMobUpdate(mob, target.Hero, () => callback.Invoke(), arenaTarget: false, followThreat: false);
            }
        });
    }

    private ServerHero? ResolveCastTarget(Mob mob, BossCastTarget cast)
        => !this.IsDisposed && this.epoch == cast.Epoch && mob.HashlinkPointer == cast.Mob && !mob.destroyed && mob.life > 0
            && mob._level?.HashlinkPointer == cast.Level && this.heroes.TryGet(cast.Owner, out var target)
            && target.HeroGeneration == cast.Generation && target.Hero.HashlinkPointer == cast.Hero
            && IsValidTarget(mob, target) ? target : null;

    public void ForgetImpale(OldMobSkill skill) => this.impaleTargets.Remove(skill.HashlinkPointer);

    public void ForgetImpales(Mob mob)
    {
        if (mob is not MamaTick)
        {
            return;
        }
        foreach (var (key, cast) in this.impaleTargets)
        {
            if (cast.Mob == mob.HashlinkPointer)
            {
                this.impaleTargets.Remove(key);
            }
        }
    }

    private void RunMobUpdate(Mob mob, Hero? hero, Action body, bool arenaTarget, bool followThreat = true,
        BossCastTarget? impaleTarget = null)
    {
        if (this.IsDisposed || mob._level?.game is not { } game)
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
        if (game == null)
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

    internal bool TryGetTargetHero(Mob mob, Entity? entity, out ServerHero hero)
        => this.heroes.TryGet(entity, out hero) && IsValidTarget(mob, hero);

    internal static bool IsValidTarget(Mob mob, ServerHero hero)
        => !mob.destroyed && hero.CanBeMobTarget && mob._level is { } level
            && hero.Hero._level?.HashlinkPointer == level.HashlinkPointer;

    private Beheaded? ResolveMobHero(Mob mob)
    {
        if (!mob.destroyed && this.TryGetTargetHero(mob, mob.aTarget ?? mob.nemesisTarget, out var hero))
        {
            return hero.Hero;
        }
        return null;
    }

    private ServerHero? ResolveBossTarget(Mob mob)
    {
        if (this.TryGetTargetHero(mob, mob.aTarget, out var target)
            || this.TryGetTargetHero(mob, mob.nemesisTarget, out target))
        {
            return target;
        }
        if (mob.destroyed || mob._level?.map is not { } map)
        {
            return null;
        }

        var boss = mob is HandBase hand ? hand.giant : mob as Boss;
        var room = boss?.bossRoom;
        ServerHero? nearest = null;
        var nearestDistance = double.PositiveInfinity;
        foreach (var hero in this.heroes.Heroes)
        {
            if (!IsValidTarget(mob, hero) || (room != null
                && map.getRoomAt(hero.Hero.cx, hero.Hero.cy)?.HashlinkPointer != room.HashlinkPointer))
            {
                continue;
            }

            var dx = (double)hero.Hero.cx - mob.cx;
            var dy = (double)hero.Hero.cy - mob.cy;
            var distance = dx * dx + dy * dy;
            if (distance < nearestDistance || (distance == nearestDistance
                && string.CompareOrdinal(hero.OwnerGuid, nearest?.OwnerGuid) < 0))
            {
                nearest = hero;
                nearestDistance = distance;
            }
        }
        return nearest;
    }

    private bool IsInvalidTarget(Mob mob, Entity target)
    {
        if (this.heroes.TryGet(target, out var hero))
        {
            return !IsValidTarget(mob, hero);
        }

        // Before world initialization there are no registered Ghosts to shadow game.hero.
        var nativeHero = this.heroes.NativeHero ?? this.gameProvider()?.hero;
        return target.destroyed || target.HashlinkPointer == nativeHero?.HashlinkPointer;
    }

    private void ValidateCurrentTargets(Mob mob)
    {
        if (!IsLivingEnemy(mob))
        {
            return;
        }

        if (mob.nemesisTarget is { } locked && this.IsInvalidTarget(mob, locked))
        {
            RemoveTarget(mob, locked);
        }
        if (!mob.destroyed && mob.aTarget is { } current && this.IsInvalidTarget(mob, current))
        {
            RemoveTarget(mob, current);
        }
    }

    private void OnCombatTargetInvalidated(Hero target)
    {
        var level = target._level;
        foreach (var entry in this.mobs.Entries.ToArray())
        {
            if (this.IsDisposed)
            {
                return;
            }
            if (entry.Native is Mob mob && IsLivingEnemy(mob)
                && (level == null || mob._level.HashlinkPointer == level.HashlinkPointer))
            {
                RemoveTarget(mob, target);
            }
        }
    }

    private static bool IsLivingEnemy(Mob mob)
        => !mob.destroyed && mob.life > 0 && mob._team is { } team
            && team.HashlinkPointer == mob._level?.teamMob?.HashlinkPointer;

    private static void RemoveTarget(Mob mob, Entity target)
    {
        var pointer = target.HashlinkPointer;
        if (mob.nemesisTarget?.HashlinkPointer == pointer)
        {
            // Native clearNemesisTarget also clears an unrelated aTarget.
            mob.nemesisTarget = null;
        }
        mob.removeAllThreatFor(target);
        if (!mob.destroyed && mob.aTarget?.HashlinkPointer == pointer)
        {
            mob.setAttackTarget(null);
        }
    }

    protected override void OnTick(long nowMs)
    {
        if (nowMs < this.nextTargetCheckMs)
        {
            return;
        }
        this.nextTargetCheckMs = nowMs + TargetCheckIntervalMs;
        foreach (var entry in this.mobs.Entries.ToArray())
        {
            if (this.IsDisposed)
            {
                return;
            }
            if (entry.Native is Mob mob)
            {
                this.ValidateCurrentTargets(mob);
            }
        }
    }

    protected override void OnBeginEpoch(int epoch)
    {
        this.epoch = epoch;
        this.nextTargetCheckMs = 0;
        this.impaleTargets.Clear();
    }

    protected override void MyDispose()
    {
        this.heroes.CombatTargetInvalidated -= this.OnCombatTargetInvalidated;
        this.hooks.Dispose();
        this.impaleTargets.Clear();
    }
}
