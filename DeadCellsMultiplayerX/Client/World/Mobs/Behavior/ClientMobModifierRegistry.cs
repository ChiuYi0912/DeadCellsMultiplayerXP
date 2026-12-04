namespace DeadCellsMultiplayerX.Client.World.Mobs.Behavior;

using dc.en;
using dc.hl.types;
using dc.tool.skill;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.World.Entities;
using DeadCellsMultiplayerX.Client.World.Heroes.Remote;
using DeadCellsMultiplayerX.Contracts.MobBehavior;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Behavior;
using Serilog;

/// <summary>
/// 客户端 mob 修改器注册器
/// </summary>
internal sealed class ClientMobModifierRegistry
{
    private static readonly ILogger Logger = Log.ForContext<ClientMobModifierRegistry>();
    private readonly GuestGameSession session;
    private readonly ClientEntityStore store;
    private readonly RemoteHeroManager heroes;
    private readonly MobModifierRegistry<ClientMobModifierContext> inner = new();
    private readonly Dictionary<uint, (MobModifierEvent Event, bool Ended)> actions = [];
    private OldMobSkill? preparingFromServer;

    public ClientMobModifierRegistry(
        GuestGameSession session,
        ClientEntityStore store,
        RemoteHeroManager heroes)
    {
        this.session = session;
        this.store = store;
        this.heroes = heroes;
    }

    /// <summary>
    /// 注册一个客户端 mob 修改器工厂
    /// </summary>
    public void Register(
        Type mobType,
        Func<ClientMobModifierContext, IMobModifier> factory)
        => this.inner.Register(mobType, factory);

    /// <summary>
    /// 为客户端 mob 绑定修改器
    /// </summary>
    public bool TryAttach(Mob mob, long tick)
    {
        if (mob == null
            || !this.store.TryGetNetId(mob, out var netId))
        {
            return false;
        }

        var context = new ClientMobModifierContext(
            mob, netId, tick, this.session, this.heroes);

        return this.inner.TryAttach(context);
    }

    /// <summary>
    /// 解绑指定 mob
    /// </summary>
    public void Detach(Mob mob)
    {
        this.inner.Detach(mob);
    }

    public void RemoveAttack(uint id) => this.actions.Remove(id);

    public void ClearAttacks() => this.actions.Clear();

    public bool IsPreparingFromServer(OldMobSkill skill) => ReferenceEquals(this.preparingFromServer, skill);

    public bool IsPlayingNativeAttack(Mob mob)
        => this.store.TryGetNetId(mob, out var id) && this.actions.TryGetValue(id, out var entry)
            && !entry.Ended && NativeMobSkill.Find(mob, entry.Event.SkillId)?.chargeF > 0;

    public bool RestoreAttackTarget(Mob mob, OldMobSkill skill)
    {
        if (!this.TryGetAttack(mob, skill, out var action))
        {
            return false;
        }

        var hero = this.ResolveTargetHero(action.TargetGuid);
        if (hero != null && !hero.destroyed && ReferenceEquals(hero._level, mob._level))
        {
            mob.setAttackTarget(hero);
            mob.setNemesisTarget(hero);
        }
        return true;
    }

    public bool TryGetAttack(Mob mob, OldMobSkill skill, out MobModifierEvent action)
    {
        if (this.store.TryGetNetId(mob, out var id) && this.actions.TryGetValue(id, out var entry)
            && !entry.Ended && this.session.SyncedTimeMs - entry.Event.ServerTimeMs <= 30_000
            && entry.Event.SkillId == skill.id.ToString())
        {
            action = entry.Event;
            return true;
        }

        action = null!;
        return false;
    }

    /// <summary>
    /// 查询 mob 是否由修改器接管
    /// </summary>
    public bool TryGet(Mob mob, out IMobModifier modifier)
        => this.inner.TryGet(mob, out modifier);

    /// <summary>
    /// 客户端 AI 锁定拦截；null 表示没有修改器处理
    /// </summary>
    public bool? DispatchAiLocked(Mob mob, long tick)
        => this.inner.DispatchAiLocked(mob, tick);

    /// <summary>
    /// 客户端每帧更新拦截；返回 true 时调用方跳过默认表现
    /// </summary>
    public bool DispatchClientUpdate(Mob mob, long tick)
        => this.inner.DispatchClientUpdate(mob, tick);

    /// <summary>
    /// 客户端自定义事件：注册过修改器的 mob 交给修改器；
    /// 其余 mob 统一按技能 id 释放
    /// </summary>
    public void DispatchClientEvent(
        Mob mob, MobModifierEvent evt, long tick)
    {
        if (evt.Kind is MobModifierEventKind.ActionStarted or MobModifierEventKind.ActionEnded)
        {
            if (this.actions.TryGetValue(evt.NetId, out var previous) && previous.Event.ActionId >= evt.ActionId)
            {
                if (evt.Kind == MobModifierEventKind.ActionEnded && previous.Event.ActionId == evt.ActionId && !previous.Ended)
                {
                    this.actions[evt.NetId] = (evt, true);
                    var skill = NativeMobSkill.Find(mob, previous.Event.SkillId);
                    if (skill != null && skill.chargeF > 0)
                    {
                        skill.interrupt();
                    }
                }
                return;
            }
            this.actions[evt.NetId] = (evt, evt.Kind == MobModifierEventKind.ActionEnded);
            if (evt.Kind == MobModifierEventKind.ActionEnded)
            {
                return;
            }
        }

        if (this.inner.TryGet(mob, out _))
        {
            var handled = this.inner.DispatchClientEventHandled(mob, tick);

            this.inner.DispatchClientEvent(mob, evt, tick);

            if (!handled)
            {
                this.PrepareSkill(mob, evt);
            }

            return;
        }

        this.PrepareSkill(mob, evt);
    }

    /// <summary>
    /// 未注册修改器的 mob 统一释放收到的技能事件
    /// </summary>
    private void PrepareSkill(Mob mob, MobModifierEvent evt)
    {
        if (mob == null || mob.destroyed || evt == null)
        {
            return;
        }

        if (evt.Kind != MobModifierEventKind.ActionStarted
            || string.IsNullOrEmpty(evt.SkillId))
        {
            return;
        }

        var skill = NativeMobSkill.Find(mob, evt.SkillId);
        if (skill == null)
        {
            Logger.Warning("Mob action skill missing: mob={NetId} skill={SkillId} action={ActionId}",
                evt.NetId, evt.SkillId, evt.ActionId);
            return;
        }

        var data = evt.SkillRatio is double value && double.IsFinite(value) && value is >= int.MinValue and <= int.MaxValue
            ? (int?)value : null;
        var hasTarget = !string.IsNullOrEmpty(evt.TargetGuid);
        var hero = hasTarget ? this.ResolveTargetHero(evt.TargetGuid) : null;
        if (hasTarget && (hero == null || hero.destroyed || !ReferenceEquals(hero._level, mob._level)))
        {
            Logger.Warning("Mob action target unavailable: mob={NetId} skill={SkillId} action={ActionId} target={TargetGuid}",
                evt.NetId, evt.SkillId, evt.ActionId, evt.TargetGuid);
            return;
        }

        var previous = this.preparingFromServer;
        this.preparingFromServer = skill;
        try
        {
            if (hero != null)
            {
                mob.setAttackTarget(hero);
                mob.setNemesisTarget(hero);
            }
            var prepared = hero == null ? skill.prepare(data) : skill.prepareOnOwnerTarget(true, data);
            if (!prepared)
            {
                Logger.Warning("Mob action preparation rejected: mob={NetId} skill={SkillId} action={ActionId}",
                    evt.NetId, evt.SkillId, evt.ActionId);
            }
        }
        finally
        {
            this.preparingFromServer = previous;
        }
    }

    private Hero? ResolveTargetHero(string guid)
    {
        if (!string.IsNullOrEmpty(guid)
            && this.heroes.TryGetActionProxy(guid, out var proxy)
            && proxy.Hero != null
            && !proxy.Hero.destroyed)
        {
            proxy.SetPlaceholderVitals();
            return proxy.Hero;
        }

        return string.Equals(guid, this.session.LocalGuid, StringComparison.Ordinal) ? this.session.LocalHero : null;
    }

    /// <summary>
    /// mob 初始化技能后分发
    /// </summary>
    public void DispatchInitSkills(
        Mob mob, ArrayObj oldSkills,
        ArrayObj skills, long tick)
        => this.inner.DispatchInitSkills(mob, oldSkills, skills, tick);

    public void OnMobFixedUpdate(Mob mob, long tick)
        => this.inner.DispatchFixedUpdate(mob, tick);

    /// <summary>
    /// 清空全部绑定。
    /// </summary>
    public void Clear()
    {
        this.actions.Clear();
        this.inner.Clear();
    }
}
