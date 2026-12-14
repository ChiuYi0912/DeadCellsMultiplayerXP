namespace DeadCellsMultiplayerX.Server.World;

using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Server.World.Actors;
using DeadCellsMultiplayerX.Server.World.Doors;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Heroes.Replication;
using DeadCellsMultiplayerX.Server.World.Items;
using DeadCellsMultiplayerX.Server.World.Loot;
using DeadCellsMultiplayerX.Server.World.Mobs.Replication;
using DeadCellsMultiplayerX.Server.World.Replication.Areas;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using DeadCellsMultiplayerX.Server.World.Replication.Frames;
using Serilog;

/// <summary>Owns world state and components. WorldCoordinator owns its lifetime.</summary>
internal sealed class ServerWorld : IDisposable
{
    private readonly Thread gameThread = Thread.CurrentThread;
    private readonly Func<long> getTime;
    private readonly ILogger logger = Log.ForContext<ServerWorld>();
    private readonly CancellationTokenSource lifetime = new();
    private readonly CancellationToken token;
    private readonly ServerMobEntityHandler mobEntities;
    private readonly ServerLootRuntime loot;
    private readonly LootAllocation allocation;
    private readonly ServerItemDropHandler itemDrops;
    private readonly ServerDoorEntityHandler doors;
    private readonly ServerHeroCombatVisuals combatVisuals;

    public bool IsDisposed { get; private set; }
    public bool IsRunning { get; private set; }
    public int Epoch { get; }
    public ClientFrameCollector ClientFrames { get; }
    public ServerEntityRegistry Entities { get; } = new();
    public ServerLevelAreaAffectRegistry AreaAffects { get; } = new();
    public EntityFrameBuilder EntityBuilder { get; }
    public WorldFrameBuilder Frames { get; }
    public ServerActorRuntime Actors { get; }
    /// <summary>供世界初始化和成员变更使用；由 Actor 的 Hero 组件负责销毁。</summary>
    public ServerHeroRoster Heroes { get; }

    public ServerWorld(Func<long> getTime, int epoch, ServerHeroRoster heroes, ServerDoorKeys doorKeys)
    {
        this.getTime = getTime;
        this.Epoch = epoch;
        this.Heroes = heroes;
        this.ClientFrames = new(getTime);
        this.token = this.lifetime.Token;

        var entityHandlers = new ServerEntityHandlerRegistry();
        this.mobEntities = new(getTime);
        entityHandlers.Register(this.mobEntities);
        entityHandlers.Register(new ServerLootEntityHandler());
        this.loot = new ServerLootRuntime(this.Entities, doorKeys);
        this.allocation = new LootAllocation(this.Entities, this.loot.Pickup);
        this.doors = new ServerDoorEntityHandler(this.Entities, doorKeys, this.loot.Pickup, this.Heroes);
        entityHandlers.Register(this.doors);
        this.itemDrops = new ServerItemDropHandler(this.Entities);
        entityHandlers.Register(this.itemDrops);
        this.combatVisuals = new(this.Entities);
        this.ClientFrames.HeroFrameDelivered += this.combatVisuals.Receive;
        entityHandlers.Register(this.combatVisuals);
        this.itemDrops.RegisterHooks();
        this.EntityBuilder = new(this.Entities, entityHandlers);
        this.Actors = new(this.Heroes, this.ClientFrames, this.Entities,
            getTime, () => this.ClientFrames.Epoch, this.loot, this.itemDrops, this.doors);
        this.Frames = this.Actors.CreateFrameBuilder(this.ClientFrames, this.EntityBuilder, this.AreaAffects,
            this.loot.Pickup.CollectPendingAwards, this.loot.CollectBrokenGoldNuggets, this.itemDrops.CollectPendingAwards);
        // Initialize before native creation registers entities.
        this.Frames.BeginEpoch(epoch);
        this.Actors.BeginEpoch(epoch);
        this.mobEntities.RegisterHooks();
        this.doors.Start();
    }

    public void AddGuest(string guid, Func<ClientFrameRangeRequest, Task<ClientFrameBundle>> requestFrames)
    {
        this.VerifyActive();
        this.Heroes.AddClient(guid);
        this.ClientFrames.Register(guid, request => requestFrames(request).WaitAsync(this.token));
    }

    public void RemoveGuest(string guid)
    {
        this.VerifyActive();
        this.ClientFrames.Unregister(guid);
        this.combatVisuals.RemoveOwner(guid);
        this.Heroes.RemoveClient(guid);
    }

    public WorldFrame? Tick(double dt)
    {
        this.VerifyActive();
        if (!this.IsRunning)
        {
            return null;
        }
        this.itemDrops.RegisterReadyDrops();
        var now = this.getTime();
        this.doors.ScanLevels(dc.pr.Game.Class.ME, now);
        this.ClientFrames.Tick(now);
        this.combatVisuals.Sweep(now);
        this.Actors.Tick(now);
        if (this.IsDisposed)
        {
            return null;
        }
        this.allocation.TickMagnets(this.Heroes, this.ClientFrames, now);
        if (this.IsDisposed)
        {
            return null;
        }
        var frame = this.Frames.Build(dt, now);
        if (frame != null)
        {
            this.allocation.MarkPublishedMagnets(frame);
        }
        return frame;
    }

    public void Start()
    {
        this.VerifyActive();
        this.itemDrops.RegisterReadyDrops();
        this.doors.ScanLevels(dc.pr.Game.Class.ME, this.getTime());
        this.IsRunning = true;
    }

    public void Stop()
    {
        this.VerifyGameThread();
        this.IsRunning = false;
    }

    public uint SpawnLoot(dc.pr.Level level, LootSpawnData data)
    {
        this.VerifyActive();
        var map = this.IsRunning ? level.map : null;
        var cannotSpawnLoot = map == null || data.Cx < 0 || data.Cx >= map.wid
            || data.Cy < 0 || data.Cy >= map.hei;
        if (cannotSpawnLoot)
        {
            return 0;
        }
        return this.loot.Spawn(level, data);
    }

    public void ReceiveClientFrame(string guid, ClientWorldFrame frame)
    {
        this.VerifyActive();
        if (this.IsRunning && frame != null)
        {
            var frameEpochMatchesEpoch = frame.Epoch == this.Epoch;
            if (frameEpochMatchesEpoch)
            {
                this.loot.Pickup.AcknowledgeAwards(guid, frame.AppliedLootAward);
                this.itemDrops.AcknowledgeAwards(guid, frame.AppliedItemDropAward);
                this.ClientFrames.ReceiveClientFrame(guid, frame);
            }
        }
    }

    private void VerifyActive()
    {
        this.VerifyGameThread();
        ObjectDisposedException.ThrowIf(this.IsDisposed, this);
    }

    private void VerifyGameThread()
    {
        var currentThreadDiffersFromGameThread = Thread.CurrentThread != this.gameThread;
        if (currentThreadDiffersFromGameThread)
        {
            throw new InvalidOperationException("Server world must be accessed on the game thread.");
        }
    }

    public void Dispose()
    {
        this.VerifyGameThread();
        if (this.IsDisposed)
        {
            return;
        }
        this.IsDisposed = true;
        this.IsRunning = false;
        this.Cleanup(this.lifetime.Cancel, "world cancellation");
        // 组件先完成原生清理，再解除各自的 Hook；注册表此时仍可查询。
        this.Cleanup(this.Actors.Dispose, "actor components and client heroes");
        this.Cleanup(this.mobEntities.Dispose, "mob animation capture");
        this.ClientFrames.HeroFrameDelivered -= this.combatVisuals.Receive;
        this.Cleanup(this.itemDrops.Dispose, "item drops");
        this.Cleanup(this.doors.Dispose, "door trigger hook");
        this.Cleanup(this.loot.Dispose, "loot");
        this.Cleanup(this.Frames.Clear, "world frame history");
        this.Cleanup(this.ClientFrames.Clear, "client frames");
        this.Cleanup(this.Entities.ResetWorld, "entity registry");
        this.Cleanup(this.AreaAffects.Dispose, "area affects");
        this.lifetime.Dispose();
    }

    private void Cleanup(Action cleanup, string resource)
    {
        try
        { cleanup(); }
        catch (Exception ex) { this.logger.Warning(ex, "World cleanup failed: {Resource}", resource); }
    }
}
