namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World;

using dc.en;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Doors;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Entities;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Frames;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Heroes.Local;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Heroes.Remote;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Heroes.Replay;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Items;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Loot;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Mobs;
using DeadCellsMultiplayerX.Client.UI.DebugTools;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Gameplay.Levels;

/// <summary>
/// 客户端世界组合根
/// </summary>
internal sealed class ClientWorld : Disposable
{
    private readonly int gameThreadId = Environment.CurrentManagedThreadId;
    private bool started;

    private readonly WorldFrameReceiver frameReceiver;
    private readonly RemoteHeroes remoteHeroes;
    private readonly ClientEntityStore entityStore;
    private readonly ClientEntityReplication entityReplication;

    internal ClientMobReplicator Mobs { get; }
    private readonly ClientLootReplicator loot;
    private readonly ClientItemDropReplicator itemDrops;
    private readonly ClientDoorReplicator doors;

    private readonly LocalHeroTracker localHeroTracker;
    private readonly HeroActionReplay actionReplay;
    private readonly ClientAreaAffectState areaAffects;

    public ClientWorld(GuestGameSession session, ClientAreaAffectState areas, GoldNuggets gold, int minimumEpochExclusive)
    {
        var localGuid = session.LocalGuid;
        this.areaAffects = areas;
        this.frameReceiver = new WorldFrameReceiver(session, this.DispatchWorldFrame, minimumEpochExclusive);
        this.entityStore = new ClientEntityStore();
        this.loot = new ClientLootReplicator(localGuid, this.entityStore, this.frameReceiver.History, gold);
        this.itemDrops = new ClientItemDropReplicator(session, this.entityStore);
        this.doors = new ClientDoorReplicator(session, this.entityStore);

        this.localHeroTracker = new LocalHeroTracker(session.Levels);
        this.remoteHeroes = new RemoteHeroes(
            session.Clock, this.localHeroTracker.State, localGuid,
            this.frameReceiver.History, this.frameReceiver.HeroSpawns);
        this.Mobs = new ClientMobReplicator(
            session, this.remoteHeroes, this.frameReceiver.History, this.entityStore, this.frameReceiver.RequestResync);
        this.actionReplay = new HeroActionReplay(localGuid, session.Actions, this.remoteHeroes);
        this.entityReplication = new ClientEntityReplication(this.entityStore);
        this.entityReplication.RegisterHandler(this.Mobs);
        this.entityReplication.RegisterHandler(this.loot);
        this.entityReplication.RegisterHandler(this.itemDrops);
        this.entityReplication.RegisterHandler(this.doors);
        this.entityReplication.RegisterHandler(new ClientHeroCombatVisuals(localGuid, this.frameReceiver.History, this.entityStore));
        this.entityReplication.DebugLabels.Register(new MobDebugTextProvider(session));

        this.frameReceiver.BaselineDelivered += this.OnBaselineDelivered;
    }

    /// <summary>Raised after a baseline has been applied to this world's components.</summary>
    public event Action<ClientWorld, int>? BaselineApplied;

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
            this.Mobs.ClearLocalMobs(GameLevels.Loaded(dc.pr.Game.Class.ME));
            ObjectDisposedException.ThrowIf(this.IsDisposed, this);
        }

        this.started = true;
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

        this.VerifyGameThread();
        this.remoteHeroes.Tick(nowMs);
        this.actionReplay.Tick(nowMs);
        this.frameReceiver.Tick(nowMs);
        this.entityReplication.Tick(nowMs);
    }

    /// <summary>
    /// 当前世界帧 epoch
    /// </summary>
    internal int Epoch => this.frameReceiver.Epoch;
    internal long AppliedLootAward => this.loot.AppliedAward;
    internal long AppliedItemDropAward => this.itemDrops.AppliedAward;
    internal IClientItemDropLookup ItemDrops => this.itemDrops.Lookup;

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
        this.VerifyGameThread();
        this.actionReplay.ReadReceipts(frame);
        this.remoteHeroes.ReadFrame(frame);
        // Native hero callbacks may retire this world. Areas outlive it.
        if (this.IsDisposed)
        {
            return;
        }
        this.areaAffects.ReadFrame(frame);
        this.actionReplay.QueuePresentation(frame);
        this.entityReplication.ReadFrame(frame);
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
        this.BaselineApplied = null;
        this.frameReceiver.BaselineDelivered -= this.OnBaselineDelivered;
        this.DisposeSafely(this.frameReceiver, "world frame receiver");
        this.DisposeSafely(this.actionReplay, "action replay");
        this.DisposeSafely(this.entityReplication, "entity replication");
        this.DisposeSafely(this.Mobs, "mob replicas");
        this.DisposeSafely(this.itemDrops, "item drop hooks");
        this.DisposeSafely(this.doors, "door trigger hook");
        this.DisposeSafely(this.loot, "loot hooks");
        this.DisposeSafely(this.remoteHeroes, "remote heroes");
        this.DisposeSafely(this.localHeroTracker, "local hero tracker");
    }
}
