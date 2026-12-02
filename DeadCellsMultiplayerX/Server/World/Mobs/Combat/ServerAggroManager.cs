namespace DeadCellsMultiplayerX.Server.World.Mobs.Combat;

using dc;
using dc.en;
using dc.pr;
using dc.tool.atk;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using DeadCellsMultiplayerX.Server.World.Heroes;

/// <summary>
/// 服务端 Ghost 仇恨协调器
/// </summary>
/// <remarks>
/// 绑定 Ghost 队伍、mob 注册表与游戏实例
/// </remarks>
internal sealed class ServerAggroManager : ServerActorComponent
{
    private void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_Mob.updateThreat += this.Hook_Mob_updateThreat,
            () => Hook_Mob.updateThreat -= this.Hook_Mob_updateThreat);
        group.Subscribe(
            () => Hook_Mob.setNemesisTarget += this.Hook_Mob_setNemesisTarget,
            () => Hook_Mob.setNemesisTarget -= this.Hook_Mob_setNemesisTarget);

    }

    /// <summary>
    /// 目标巡检间隔
    /// </summary>
    private const long THINK_INTERVAL_MS = 100;

    private readonly ServerHeroManager heroes;
    private readonly ServerEntityRegistry mobs;
    private readonly Func<Game?> gameProvider;
    private readonly HookGroup hooks = new();

    private long nextThinkMs;

    public ServerAggroManager(ServerHeroManager heroes, ServerEntityRegistry mobs, Func<Game?> gameProvider)
    {
        this.heroes = heroes;
        this.mobs = mobs;
        this.gameProvider = gameProvider;
        this.RegisterHooks(this.hooks);
    }

    private void Hook_Mob_updateThreat(Hook_Mob.orig_updateThreat orig, Mob self)
    {
        orig(self);
        if (!this.IsDisposed)
        {
            this.OnThreatUpdated(self);
        }
    }

    private void Hook_Mob_setNemesisTarget(Hook_Mob.orig_setNemesisTarget orig, Mob self, Entity target)
    {
        if (!this.IsDisposed && this.TryRedirectNemesis(self, target, out var redirected))
        {
            if (redirected == null)
            {
                self.clearNemesisTarget();
                return;
            }

            target = redirected;
        }

        orig(self, target);
    }

    /// <summary>
    /// 在 mob 原版 AI 已经锁定 Ghost 时，临时把 game.hero 指向该 Ghost
    /// </summary>
    public void RunAsMobHero(Mob mob, Action body) => this.RunAsHero(this.ResolveMobHero(mob), body);

    internal (Game? Game, Hero? Hero) ResolveMobHeroContext(Mob mob)
    {
        var hero = this.ResolveMobHero(mob);
        return (this.gameProvider(), hero);
    }

    /// <summary>
    /// 在指定 Hero 上下文里执行原版代码，结束后恢复全局 game.hero
    /// 同时把 viewport 临时伪装成覆盖全图：
    /// 某些 mob 需要判断相机距离
    /// </summary>
    public void RunAsHero(Hero? hero, Action body)
    {
        var game = this.gameProvider();
        if (game == null)
        {
            body();
            return;
        }

        using (HeroContextScope.Enter(game, hero))
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                this.Logger.Warning(ex,
                    "Mob hero-context failed: hero={Hero}", hero?.type);
            }
        }
    }

    /// <summary>
    /// 当前 mob 原版 AI 已经选中的 Ghost
    /// </summary>
    public Hero? ResolveMobHero(Mob mob)
    {
        if (mob == null || mob.destroyed)
        {
            return null;
        }

        var target = mob.aTarget as Hero ?? mob.nemesisTarget as Hero;
        return this.IsUsableClientHero(target) ? target : null;
    }

    /// <summary>
    /// 造成这次攻击的 Ghost
    /// </summary>
    public Hero? ResolveAttackerHero(AttackData? atk)
    {
        var entity = atk?.carrier ?? atk?.source;
        return entity is Hero hero && this.IsUsableClientHero(hero)
            ? hero
            : null;
    }

    /// <summary>
    /// 清理跨关卡/死亡/断线的 Ghost 目标
    /// </summary>
    protected override void OnTick(long nowMs)
    {
        if (nowMs < this.nextThinkMs)
        {
            return;
        }

        this.nextThinkMs = nowMs + THINK_INTERVAL_MS;

        var game = this.gameProvider();
        if (game == null || this.heroes.Heroes.Count == 0)
        {
            return;
        }

        foreach (var entry in this.mobs.Entries)
        {
            if (entry.Native is Mob mob)
            {
                this.ValidateCurrentTarget(mob, game);
            }
        }
    }

    /// <summary>
    /// 原版 updateThreat 之后调用，只做目标校验，不改变正常选择
    /// </summary>
    private void OnThreatUpdated(Mob mob)
    {
        var game = this.gameProvider();
        if (game == null || this.heroes.Heroes.Count == 0)
        {
            return;
        }

        this.ValidateCurrentTarget(mob, game);
    }

    /// <summary>
    /// 阻止 mob 硬锁定服务端假人；Ghost 目标只校验有效性
    /// </summary>
    private bool TryRedirectNemesis(
        Mob mob, Entity? requested, out Entity? target)
    {
        target = requested;

        if (requested == null)
        {
            return false;
        }

        // 先按 Ghost 校验, mob 上下文里 game.hero 会被临时指向 Ghost，
        // 不能再把这个 Ghost 当成服务端假人改掉
        if (this.heroes.TryGet(requested, out var hero))
        {
            if (IsValidTarget(mob, hero))
            {
                return false;
            }

            target = null;
            return true;
        }

        var game = this.gameProvider();
        if (game?.hero != null && ReferenceEquals(requested, game.hero))
        {
            target = null;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 校验 mob 当前的 aTarget / nemesisTarget
    /// 清理跨关卡、死亡、断线的 Ghost，以及服务端假人
    /// </summary>
    private void ValidateCurrentTarget(Mob mob, Game game)
    {
        if (mob == null || mob.destroyed || mob.life <= 0)
        {
            return;
        }

        if (mob._level == null || !ReferenceEquals(mob._team, mob._level.teamMob))
        {
            return;
        }

        this.ValidateNemesis(mob, game);

        var target = mob.aTarget;
        if (target == null)
        {
            return;
        }

        if (this.heroes.TryGet(target, out var hero))
        {
            if (!IsValidTarget(mob, hero))
            {
                ClearTarget(mob, target);
            }

            return;
        }

        // 服务端假人没有玩家控制，不允许成为目标
        if (game.hero != null && ReferenceEquals(target, game.hero))
        {
            ClearTarget(mob, target);
        }
    }

    /// <summary>
    /// 单独校验 nemesisTarget
    /// Ghost 在 mob 上下文里可能就是 game.hero，不能误当成假人清掉
    /// </summary>
    private void ValidateNemesis(Mob mob, Game game)
    {
        var nemesis = mob.nemesisTarget;
        if (nemesis == null)
        {
            return;
        }

        // Ghost 在 mob 上下文里可能就是 game.hero
        // 必须先用 Ghost 身份校验
        if (this.heroes.TryGet(nemesis, out var hero))
        {
            if (!IsValidTarget(mob, hero))
            {
                mob.clearNemesisTarget();
            }

            return;
        }

        if (game.hero != null && ReferenceEquals(nemesis, game.hero))
        {
            mob.clearNemesisTarget();
        }
    }

    /// <summary>
    /// Hero 是否为当前可参与战斗的 Ghost
    /// </summary>
    private bool IsUsableClientHero(Hero? hero)
        => hero != null
            && !hero.destroyed
            && this.heroes.TryGet(hero, out var found)
            && IsValidClientHero(found);

    /// <summary>
    /// Ghost 是否可作为该 mob 的合法目标（存活、同关卡）
    /// </summary>
    private static bool IsValidTarget(Mob mob, ServerHero hero)
        => IsValidClientHero(hero)
            && ReferenceEquals(hero.Level, mob._level);

    /// <summary>
    /// Ghost 是否处于可被 mob 选中的战斗状态
    /// </summary>
    private static bool IsValidClientHero(ServerHero hero)
        => hero != null
            && hero.IsAlive
            && hero.CombatEnabled
            && !hero.IsDead
            && hero.Life > 0
            && hero.Entity is { destroyed: false };

    /// <summary>
    /// 清除对目标的仇恨并解除 mob 的攻击目标
    /// </summary>
    private static void ClearTarget(Mob mob, Entity target)
    {
        mob.removeAllThreatFor(target);
        mob.setAttackTarget(null);
    }

    protected override void OnBeginEpoch(int epoch) => this.nextThinkMs = 0;

    protected override void MyDispose()
    {
        this.hooks.Dispose();
        this.nextThinkMs = 0;
    }
}
