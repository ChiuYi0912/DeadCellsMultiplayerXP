namespace DeadCellsMultiplayerX.Server.World;

using dc;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.EntityEvents;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Heroes.Actions.Commands;
using DeadCellsMultiplayerX.Server.World.Heroes.Replication;
using DeadCellsMultiplayerX.Server.World.Heroes.Shield;
using DeadCellsMultiplayerX.Server.World.Mobs.Behavior;
using DeadCellsMultiplayerX.Server.World.Mobs.Combat;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using DeadCellsMultiplayerX.Server.World.Replication.Frames;
using Serilog;

internal sealed class ServerActorRuntime : IServerEntityEventSource, IDisposable
{
    private static readonly ILogger Logger = Log.ForContext("SourceContext", "ServerActorRuntime");

    private readonly ServerActorState actorState;
    private readonly SpawnSynchronizer spawns;
    private readonly ServerHeroMessages messages;
    private readonly ServerTeamManager teams;
    private readonly ServerMobEventOutbox mobEvents;
    private readonly ServerMobAttackRouter mobAttacks;
    private bool disposed;

    public ServerActorRuntime(ClientFrameCollector frames, ServerEntityRegistry entities,
        ServerEntityHistory history, Func<long> getTime, Func<int> getEpoch)
    {
        this.actorState = new ServerActorState();
        this.spawns = new SpawnSynchronizer(frames);
        var spawner = new ServerHeroSpawner(
            this.actorState, this.spawns);
        this.Shield = new ShieldAttackArbiter(
            this.actorState, entities, getTime);
        this.teams = new ServerTeamManager(
            this.actorState,
            frames,
            spawner,
            () => Game.Class.ME);
        this.Aggro = new ServerAggroManager(
            this.teams,
            entities,
            () => Game.Class.ME);
        this.messages = new ServerHeroMessages(
            this.actorState,
            spawner,
            this.spawns,
            frames,
            entities,
            history,
            getTime,
            () => Game.Class.ME);

        this.mobEvents = new ServerMobEventOutbox();
        this.mobAttacks = new ServerMobAttackRouter(events: this.mobEvents);
        var mobModifiers = new ServerMobModifierRegistry(
            entities, getEpoch, getTime, this.teams, this.mobAttacks, this.mobEvents);
        this.Mobs = new ServerMobRuntime(
            mobModifiers, this.Aggro, getTime);
    }

    /// <summary>
    /// 服务端 Ghost 仇恨协调器
    /// </summary>
    public ServerAggroManager Aggro { get; }

    /// <summary>
    /// 服务端 mob 运行时入口
    /// </summary>
    public ServerMobRuntime Mobs { get; }

    /// <summary>
    /// 盾牌原生格挡/反击观测器。
    /// </summary>
    public ShieldAttackArbiter Shield { get; }

    /// <summary>
    /// 动作处理日志，供调试命令导出。
    /// </summary>
    public HeroCommandJournal Journal => this.messages.Journal;

    /// <summary>
    /// 每个游戏 tick 同步 Ghost 位置/队伍并推进仇恨协调
    /// </summary>
    public void Tick(long nowMs, IReadOnlyCollection<string> guests)
    {
        if (this.disposed)
        {
            return;
        }
        this.teams.Sync(guests, nowMs);
        if (this.disposed)
        {
            return;
        }
        this.Aggro.Tick(nowMs);
        this.Mobs.Tick(nowMs);
        _ = this.mobAttacks.Tick(nowMs);
    }

    /// <summary>
    /// 查找可战斗 Ghost
    /// </summary>
    public bool TryGetCombatant(Entity entity, out ServerHero hero)
        => this.teams.TryGet(entity, out hero);

    /// <summary>
    /// 世界重置
    /// </summary>
    public void BeginEpoch(int value)
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);
        this.actorState.BeginEpoch(value);
        this.teams.Clear();
        this.messages.BeginEpoch();
        this.Shield.Clear();

        this.Mobs.Clear();
        this.mobEvents.Clear();
        this.mobAttacks.Clear();

        Logger.Information("Ghost action epoch begin: {Epoch}", value);
    }

    /// <summary>
    /// 清理 ServerHeroCombatProxy 与待广播事件
    /// </summary>
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }
        this.disposed = true;
        this.messages.Dispose();
        this.actorState.Reset();
        this.teams.Clear();
        this.Shield.Clear();
        this.Mobs.Clear();
        this.mobEvents.Clear();
        this.mobAttacks.Clear();
    }

    /// <summary>
    /// 客户端断线时清理
    /// </summary>
    public void RemoveGuest(string guid)
    {
        this.teams.Forget(guid);
        this.actorState.RemoveGuest(guid);
    }

    /// <summary>
    /// 处理随上传帧到达的英雄动作命令。
    /// </summary>
    public void HandleCommands(
        string senderGuid,
        IReadOnlyList<HeroCommandMessage> commands)
    {
        if (this.disposed || commands == null)
        {
            return;
        }

        foreach (var command in commands)
        {
            this.messages.Handle(senderGuid, command);
        }
    }

    /// <summary>
    /// 用客户端最新 spawn 同步所有 ServerHeroCombatProxy 的完整装备。
    /// </summary>
    public void SyncEquipment() => this.spawns.SyncAll(this.actorState.Actors);

    /// <summary>
    /// 读取待广播的动作结果
    /// </summary>
    public List<HeroEventMessage> PeekHeroEvents()
    {
        this.Shield.Clear();
        return this.actorState.PeekEvents();
    }

    public void CommitHeroEvents(int count) => this.actorState.CommitEvents(count);

    /// <inheritdoc />
    public IReadOnlyList<EntityEvent> PeekEntityEvents() => this.mobEvents.Peek();

    /// <inheritdoc />
    public void CommitEntityEvents(int count) => this.mobEvents.Commit(count);
}
