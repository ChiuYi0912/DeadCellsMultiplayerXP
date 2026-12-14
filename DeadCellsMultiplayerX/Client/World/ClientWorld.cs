namespace DeadCellsMultiplayerX.Client.World;

using dc.en;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.UI.DebugTools;
using DeadCellsMultiplayerX.Client.World.Doors;
using DeadCellsMultiplayerX.Client.World.Entities;
using DeadCellsMultiplayerX.Client.World.Frames;
using DeadCellsMultiplayerX.Client.World.Heroes.Local;
using DeadCellsMultiplayerX.Client.World.Heroes.Remote;
using DeadCellsMultiplayerX.Client.World.Heroes.Replay;
using DeadCellsMultiplayerX.Client.World.Items;
using DeadCellsMultiplayerX.Client.World.Loot;
using DeadCellsMultiplayerX.Client.World.Mobs;
using DeadCellsMultiplayerX.Client.World.Mobs.Replication;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.MobBehavior;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Networking.HeroMessages;

/// <summary>
/// 客户端世界组合根
/// </summary>
internal sealed class ClientWorld : Disposable
{
    private readonly int gameThreadId = Environment.CurrentManagedThreadId;
    private readonly List<IClientWorldComponent?> components = [];
    private int dispatchDepth;
    private int dispatchComponentCount;
    private bool hasRemovedComponents;
    private bool started;

    private readonly WorldFrameReceiver frameReceiver;
    private readonly RemoteHeroes remoteHeroes;
    private readonly ClientEntityStore entityStore;
    private readonly ClientEntityReplication entityReplication;

    private readonly ClientMobReplicator remoteMobs;
    private readonly ClientLootReplicator loot;
    private readonly ClientItemDropReplicator itemDrops;
    private readonly ClientDoorReplicator doors;

    private readonly LocalHeroTracker localHeroTracker;
    private readonly HeroActionReplay actionReplay;
    private readonly ClientAreaAffectState areaAffects;

    public ClientWorld(GuestGameSession session, string localGuid, int minimumEpochExclusive = -1)
    {
        this.frameReceiver = new WorldFrameReceiver(session, this.DispatchWorldFrame, minimumEpochExclusive);
        this.entityStore = new ClientEntityStore();
        this.loot = new ClientLootReplicator(session, this.entityStore, this.frameReceiver.History);
        this.itemDrops = new ClientItemDropReplicator(session, this.entityStore);
        this.doors = new ClientDoorReplicator(session, this.entityStore);

        this.localHeroTracker = new LocalHeroTracker(session.CanRepairHeroTargetability);
        this.remoteHeroes = new RemoteHeroes(
            session, this.localHeroTracker.State, localGuid,
            this.frameReceiver.History, this.frameReceiver.HeroSpawns);
        this.SkillReplay = new MobSkillReplay(session, this.entityStore, this.remoteHeroes);
        this.remoteMobs = new ClientMobReplicator(
            session, this.SkillReplay, this.frameReceiver.History, this.entityStore, this.frameReceiver.RequestResync);
        var receiver = new HeroMessageReceiver<HeroEventMessage, bool>(HeroMessageProtocol.Catalog,
            HeroMessageDirection.ServerToClient);
        receiver.Bind<CommandResultData>(session.AcknowledgeCommand);
        receiver.Bind<WeaponExecutedData>(this.remoteHeroes.Present);
        receiver.Bind<BowReleasedData>(this.remoteHeroes.Present);
        receiver.Bind<ShieldControlledData>(this.remoteHeroes.Present);
        receiver.Bind<MobAttackObservedData>(this.remoteHeroes.Present);
        receiver.Bind<HeroVisualEffectData>(this.remoteHeroes.Present);
        receiver.Seal();
        this.actionReplay = new HeroActionReplay(localGuid, receiver);
        this.remoteHeroes.HeroRemoved += this.actionReplay.RemoveHero;
        this.entityReplication = new ClientEntityReplication(this.entityStore);
        this.entityReplication.RegisterHandler(this.remoteMobs);
        this.entityReplication.RegisterHandler(this.loot);
        this.entityReplication.RegisterHandler(this.itemDrops);
        this.entityReplication.RegisterHandler(this.doors);
        this.entityReplication.RegisterHandler(new ClientHeroCombatVisuals(localGuid, this.frameReceiver.History, this.entityStore));
        this.entityReplication.DebugLabels.Register(new MobDebugTextProvider(session));

        this.areaAffects = new ClientAreaAffectState(session);

        this.Register(this.remoteHeroes);
        this.Register(this.areaAffects);
        this.Register(this.actionReplay);
        this.Register(this.entityReplication);

        this.frameReceiver.BaselineDelivered += this.OnBaselineDelivered;
    }

    /// <summary>Raised after a baseline has been applied to this world's components.</summary>
    public event Action<ClientWorld, int>? BaselineApplied;

    /// <summary>按实例注册组件。新组件从下一次最外层分发起生效。</summary>
    public void Register(IClientWorldComponent component)
    {
        this.VerifyGameThread();
        ObjectDisposedException.ThrowIf(this.IsDisposed, this);

        foreach (var registered in this.components)
        {
            if (ReferenceEquals(registered, component))
            {
                return;
            }
        }

        this.components.Add(component);
    }

    /// <summary>立即停止分发给该实例。组件资源由其所有者释放。</summary>
    public bool Unregister(IClientWorldComponent component)
    {
        this.VerifyGameThread();

        for (var index = 0; index < this.components.Count; index++)
        {
            if (!ReferenceEquals(this.components[index], component))
            {
                continue;
            }

            var dispatchDepthIsZero = this.dispatchDepth == 0;
            if (dispatchDepthIsZero)
            {
                this.components.RemoveAt(index);
            }
            else
            {
                this.components[index] = null;
                this.hasRemovedComponents = true;
            }

            return true;
        }

        return false;
    }

    /// <summary>The owner must publish this world before starting network delivery.</summary>
    public void Start(bool enteredFromPreviousLevel)
    {
        ObjectDisposedException.ThrowIf(this.IsDisposed, this);
        if (this.started)
        {
            return;
        }
        if (enteredFromPreviousLevel)
        {
            this.remoteMobs.ClearLocalMobs(GameLevels.Loaded(GuestGameSession.Game));
            ObjectDisposedException.ThrowIf(this.IsDisposed, this);
        }

        this.started = true;
        this.loot.Start();
        this.itemDrops.Start();
        this.doors.Start();
        this.frameReceiver.Start();
    }

    /// <summary>
    /// 处理接收到的世界帧
    /// </summary>
    public void ReceiveWorldFrame(WorldFrame frame)
    {
        var startedAndIsNotDisposed = this.started && !this.IsDisposed;
        if (startedAndIsNotDisposed)
        {
            this.frameReceiver.Receive(frame);
        }
    }

    /// <summary>
    /// 推进世界帧与怪物同步的定时逻辑
    /// </summary>
    public void Tick(long nowMs)
    {
        var isInactive = !this.started || this.IsDisposed;
        if (isInactive)
        {
            return;
        }

        this.BeginComponentDispatch();
        try
        {
            this.DispatchComponents(nowMs, static (component, nowMs) => component.TickBeforeFrameReceiver(nowMs));
            if (!this.IsDisposed)
            {
                this.frameReceiver.Tick(nowMs);
                this.DispatchComponents(nowMs, static (component, nowMs) => component.TickAfterFrameReceiver(nowMs));
            }
        }
        finally
        {
            this.EndComponentDispatch();
        }
    }

    /// <summary>
    /// 当前世界帧 epoch
    /// </summary>
    internal int Epoch => this.frameReceiver.Epoch;
    internal long AppliedLootAward => this.loot.AppliedAward;
    internal long AppliedItemDropAward => this.itemDrops.AppliedAward;
    internal IClientItemDropLookup ItemDrops => this.itemDrops.Lookup;

    /// <summary>
    /// 客户端 mob 修改器入口
    /// </summary>
    internal MobSkillReplay SkillReplay { get; }

    /// <summary>
    /// 当前是否正在应用服务端区域效果
    /// </summary>
    internal bool IsApplyingServerAreaAffect => this.areaAffects.IsApplyingServer;

    internal bool IsDeathSuppressed(Mob mob) => this.remoteMobs.IsDeathSuppressed(mob);
    internal bool TryGetMobForKillReport(Mob mob, out uint netId) => this.remoteMobs.TryGetMobForKillReport(mob, out netId);
    internal bool RecordLocalMobDeath(Mob mob, uint netId) => this.remoteMobs.RecordLocalDeath(mob, netId);
    internal void PredictMobDamage(PendingMobDamage damage) => this.remoteMobs.PredictDamage(damage);
    internal void ClearMobDamagePredictions() => this.remoteMobs.ClearDamagePredictions();
    internal bool IsReplicatedMob(Mob mob) => !this.IsDisposed && this.entityStore.IsReplicated(mob);
    internal bool IsRemoteCombatHero(Hero hero) => this.remoteHeroes.IsCombatProxy(hero);

    internal bool TryGetMobAttack(Mob mob, dc.tool.skill.OldMobSkill skill, out MobModifierEvent action)
        => this.SkillReplay.TryGetAttack(mob, skill, out action);
    internal void RequestGoldNugget(dc.en.inter.GoldNugget nugget) => this.loot.RequestGoldNugget(nugget);

    /// <summary>
    /// 查询 NetId 对应的远端 mob。
    /// </summary>
    internal bool TryGetRemoteMob(uint netId, out Mob mob)
    {
        if (this.entityStore.Get(netId) is Mob typed && !typed.destroyed)
        {
            mob = typed;
            return true;
        }

        mob = null!;
        return false;
    }

    /// <summary>
    /// 采集调试 UI 所需的只读快照
    /// </summary>
    internal ClientWorldStats CaptureStats()
    {
        var mobCount = 0;
        var heroCount = this.remoteHeroes.Count;
        var entityCount = 0;
        var pendingSpawns = 0;
        foreach (var record in this.entityStore.Records)
        {
            entityCount++;
            var hasLiveMobReplica = record.Kind == EntityKind.Mob
                && this.entityStore.GetByPointer(record.NativePointer) is Mob { destroyed: false };
            if (hasLiveMobReplica)
            {
                mobCount++;
            }
            if (!record.Created)
            {
                pendingSpawns++;
            }
        }

        var local = this.localHeroTracker.State;
        return new ClientWorldStats(
            this.frameReceiver.Epoch,
            this.frameReceiver.LastFrameAppliedAtMs,
            this.frameReceiver.AppliedFramesPerSecond,
            this.frameReceiver.HasBaseline,
            this.frameReceiver.LastDeliveredSequence,
            this.frameReceiver.PendingCount,
            this.frameReceiver.BufferedFrames,
            this.frameReceiver.GapCount,
            this.frameReceiver.NackSent,
            this.frameReceiver.BundleReceived,
            this.frameReceiver.ResyncCount,
            this.frameReceiver.SkippedFrames,
            this.frameReceiver.DroppedOld,
            this.frameReceiver.PendingOverflow,
            mobCount,
            this.remoteHeroes.ActionProxyCount,
            heroCount,
            entityCount,
            pendingSpawns,
            local.CurrentLevelId,
            local.SubLevelIndex,
            local.HasHero,
            local.IsAlive);
    }

    private void DispatchWorldFrame(WorldFrame frame)
    {
        this.BeginComponentDispatch();
        try
        {
            this.DispatchComponents(frame, static (component, frame) => component.OnBeforeWorldFrame(frame));
            this.DispatchComponents(frame, static (component, frame) => component.OnWorldFrame(frame));
        }
        finally
        {
            this.EndComponentDispatch();
        }
    }

    private void BeginComponentDispatch()
    {
        this.VerifyGameThread();
        var dispatchDepthIsZeroNow = this.dispatchDepth == 0;
        if (dispatchDepthIsZeroNow)
        {
            // Tick 内交付的帧继承本次 Tick 开始时的组件范围。
            this.dispatchComponentCount = this.components.Count;
        }

        this.dispatchDepth++;
    }

    private void DispatchComponents<T>(T argument, Action<IClientWorldComponent, T> callback)
    {
        for (var index = 0; index < this.dispatchComponentCount && !this.IsDisposed; index++)
        {
            var component = this.components[index];
            if (component != null)
            {
                callback(component, argument);
            }
        }
    }

    private void EndComponentDispatch()
    {
        this.dispatchDepth--;
        var shouldRemoveAll = this.dispatchDepth == 0 && this.hasRemovedComponents;
        if (shouldRemoveAll)
        {
            this.components.RemoveAll(static component => component == null);
            this.hasRemovedComponents = false;
        }
    }

    private void VerifyGameThread()
    {
        var currentManagedThreadIdDiffersFromGameThreadId = Environment.CurrentManagedThreadId != this.gameThreadId;
        if (currentManagedThreadIdDiffersFromGameThreadId)
        {
            throw new InvalidOperationException("Client world components must be accessed on the game thread.");
        }
    }

    private void OnBaselineDelivered(int epoch)
    {
        var startedAndEpochMatchesExpectedEpoch = this.started && !this.IsDisposed && this.Epoch == epoch;
        if (startedAndEpochMatchesExpectedEpoch)
        {
            this.BaselineApplied?.Invoke(this, epoch);
        }
    }

    protected override void MyDispose()
    {
        this.components.Clear();
        this.BaselineApplied = null;
        this.frameReceiver?.BaselineDelivered -= this.OnBaselineDelivered;
        this.DisposeSafely(this.frameReceiver, "world frame receiver");
        if (this.remoteHeroes != null && this.actionReplay != null)
        {
            this.remoteHeroes.HeroRemoved -= this.actionReplay.RemoveHero;
        }
        this.DisposeSafely(this.actionReplay, "action replay");
        try
        {
            this.SkillReplay.ClearAttacks();
        }
        catch (Exception ex)
        {
            this.Logger.Warning(ex, "Mob modifier cleanup failed");
        }
        this.DisposeSafely(this.entityReplication, "entity replication");
        this.DisposeSafely(this.itemDrops, "item drop hooks");
        this.DisposeSafely(this.doors, "door trigger hook");
        this.DisposeSafely(this.loot, "loot hooks");
        this.DisposeSafely(this.areaAffects, "area affects");
        this.DisposeSafely(this.remoteHeroes, "remote heroes");
        this.DisposeSafely(this.localHeroTracker, "local hero tracker");
    }
}
