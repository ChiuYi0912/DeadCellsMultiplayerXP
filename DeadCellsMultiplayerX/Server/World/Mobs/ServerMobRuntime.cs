namespace DeadCellsMultiplayerX.Server.World.Mobs;

using dc;
using dc.en;
using dc.en.mob.boss;
using dc.libs;
using dc.pr;
using dc.tool._Cooldown;
using dc.tool.skill;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.EntityEvents;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Behavior;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Server.World.Actors;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Mobs.Behavior;
using DeadCellsMultiplayerX.Server.World.Mobs.Combat;
using DeadCellsMultiplayerX.Server.World.Mobs.Hooks;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using DeadCellsMultiplayerX.Server.World.Replication.Frames;
using HaxeProxy.Runtime;

/// <summary>
/// 服务端 mob 运行时：把 Hook 的 Mob 生命周期、AI、伤害与技能事件
/// 收敛为单一入口，Hook 路由只负责适配原版签名。
/// </summary>
internal sealed class ServerMobRuntime : ServerActorComponent, IServerEntityEventSource, IServerMobHookHost
{
    private const int AI_LOCK_ID = 54525952;
    private const double INFINITE_FRAMES = double.MaxValue;

    private readonly ServerMobModifierRegistry modifiers;
    private readonly ServerEntityRegistry entities;
    private readonly ServerMobEventOutbox events;
    private readonly ServerMobAttackRouter attacks;
    private readonly ServerAggroManager aggro;
    private readonly Func<long> clock;
    private readonly HookGroup hooks = new();

    public ServerMobRuntime(ServerEntityRegistry entities, Func<int> getEpoch, Func<long> clock,
        ServerHeroManager heroes, ServerAggroManager aggro)
    {
        this.entities = entities;
        this.aggro = aggro;
        this.clock = clock;
        this.events = new ServerMobEventOutbox();
        this.attacks = new ServerMobAttackRouter(events: this.events);
        this.InfectionRespawner = new ServerMobInfectionRespawner(entities, heroes, clock, this.RemoveMob);
        this.modifiers = new ServerMobModifierRegistry(entities, getEpoch, clock, heroes, aggro, this.attacks, this.events);
        new ServerMobHooks(this).RegisterHooks(this.hooks);
        this.InfectionRespawner.RegisterHooks(this.hooks);
        this.hooks.Add(new DeathEventReceiver(this.modifiers, entities, aggro, clock));
    }

    internal ServerMobInfectionRespawner InfectionRespawner { get; }

    void IServerMobHookHost.RegisterMob(Mob mob, dc.level.Mob? descriptor, Level level)
        => this.entities.Register(mob, descriptor, level);
    void IServerMobHookHost.UnregisterMob(Mob mob)
        => this.RemoveMob(mob, EntityDespawnReason.Removed);

    private void RemoveMob(Mob mob, EntityDespawnReason reason)
    {
        this.aggro.ForgetImpales(mob);
        if (this.entities.TryGetNetId(mob, out var netId))
        {
            this.attacks.Remove(netId);
        }
        this.entities.Remove(mob, reason);
    }

    internal bool RecordAttackResult(ServerHero actor, MobAttackResultData result)
    {
        var now = this.clock();
        if (this.IsDisposed || !this.attacks.TryRecordResult(actor.OwnerGuid, actor.LevelKey, result, now, out var action))
        {
            return false;
        }

        if (result.SkillInterrupted && this.attacks.IsCurrent(action)
            && this.entities.TryGetMob(action.NetId, out var source) && !source.destroyed)
        {
            var skill = NativeMobSkill.Find(source, action.SkillId);
            if (skill != null && skill.chargeF > 0)
            {
                skill.interrupt();
            }
        }
        return true;
    }

    public void TryAttach(Mob mob)
    {
        if (!this.IsDisposed)
        {
            this.modifiers.TryAttach(mob, this.clock());
        }
    }

    public void Detach(Mob mob) => this.modifiers.Detach(mob);

    protected override void OnTick(long nowMs)
    {
        this.modifiers.Tick(nowMs);
        if (!this.IsDisposed)
        {
            this.attacks.ExpireResults(nowMs);
        }
    }

    protected override void OnBeginEpoch(int epoch) => this.Clear();

    protected override void MyDispose()
    {
        this.hooks.Dispose();
        this.Clear();
    }

    IReadOnlyList<EntityEvent> IServerEntityEventSource.PeekEntityEvents() => this.events.Peek();

    void IServerEntityEventSource.CommitEntityEvents(int count) => this.events.Commit(count);

    private void Clear()
    {
        try
        {
            this.modifiers.Clear();
        }
        finally
        {
            this.InfectionRespawner.Clear();
            this.events.Clear();
            this.attacks.Clear();
        }
    }

    public void OnPreUpdate(Mob mob, Action original)
    {
        if (!this.IsDisposed)
        {
            this.modifiers.DispatchPreUpdate(mob, this.clock());
        }
        this.aggro.RunAsMobHero(mob, original);
    }

    /// <summary>
    /// 返回 true 表示修改器已接管本帧，调用方不得再执行原版逻辑。
    /// </summary>
    public bool OnFixedUpdate(Mob mob, Action original)
    {
        if (this.IsDisposed)
        {
            original();
            return false;
        }

        var tick = this.clock();
        if (this.modifiers.DispatchFixedUpdateHandled(mob, tick))
        {
            return true;
        }

        this.modifiers.DispatchFixedUpdate(mob, tick);
        this.aggro.RunMobWithViewport(mob, original);
        return false;
    }

    public void OnPostUpdate(Mob mob, Action original)
    {
        this.aggro.RunAsMobHero(mob, original);
        if (!this.IsDisposed)
        {
            this.modifiers.DispatchPostUpdate(mob, this.clock());
        }
    }

    void IServerMobHookHost.RunBossUpdate(Mob mob, Action original)
        => this.aggro.RunBossUpdate(mob, original);

    void IServerMobHookHost.RunBossAttack(Mob mob, Action original)
        => this.aggro.RunBossAttack(mob, original);

    bool IServerMobHookHost.PrepareImpale(Mob mob, OldMobSkill skill, Func<Entity?, bool> original)
        => this.aggro.PrepareImpale(mob, skill, original);

    void IServerMobHookHost.UpdateImpale(OldMobSkill skill, Action original)
        => this.aggro.UpdateImpale(skill, original);

    HlAction IServerMobHookHost.BindImpaleDelay(Delayer delayer, HlAction callback)
        => this.aggro.BindImpaleDelay(delayer, callback);

    /// <summary>
    /// 返回 true 表示修改器已接管 AI 行为。
    /// </summary>
    public bool OnBehaviourAi(Mob mob) => !this.IsDisposed && this.modifiers.DispatchBehaviourAi(mob, this.clock());

    /// <summary>
    /// 是否把原版 AI 锁定；修改器要求锁定时写入无限冷却。
    /// </summary>
    public bool OnAiLocked(Mob mob, Func<bool> original)
    {
        if (this.IsDisposed)
        {
            return original();
        }

        var handled = this.modifiers.DispatchAiLocked(mob, this.clock());

        if (handled is null or false)
        {
            return original();
        }

        var cd = mob.cd;
        CdInst inst = cd.fastCheck.get(AI_LOCK_ID);

        if (inst == null)
        {
            inst = new CdInst(AI_LOCK_ID, INFINITE_FRAMES);
            cd.fastCheck.set(AI_LOCK_ID, inst);
            cd.cdList.push(inst);
        }
        else
        {
            inst.frames = INFINITE_FRAMES;
        }

        return true;
    }

    /// <summary>
    /// 技能准备成功后通知修改器。
    /// </summary>
    public void OnSkillPrepare(OldSkill skill, Entity? target, int? data)
    {
        if (this.IsDisposed || skill?.owner is not Mob mob)
        {
            return;
        }

        this.modifiers.DispatchSkillPrepare(
            mob, skill, target, data, this.clock());
    }

    /// <summary>
    /// 技能执行时通知修改器。
    /// </summary>
    public void OnSkillExecute(OldMobSkill skill)
    {
        if (this.IsDisposed || skill?.owner is not Mob mob)
        {
            return;
        }

        this.modifiers.DispatchSkillExecute(mob, skill, this.clock());
    }

    public void OnSkillInterrupted(Mob mob, OldMobSkill skill)
    {
        if (mob is MamaTick)
        {
            this.aggro.ForgetImpale(skill);
        }
        if (!this.IsDisposed && this.entities.TryGetNetId(mob, out var id))
        {
            this.attacks.End(id, skill.id.ToString(), this.clock());
        }
    }
}
