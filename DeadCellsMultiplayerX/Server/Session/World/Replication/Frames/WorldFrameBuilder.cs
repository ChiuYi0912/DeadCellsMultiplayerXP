namespace DeadCellsMultiplayerX.Server.Session.World.Replication.Frames;

using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Entities;
using Serilog;

/// <summary>
/// 服务端世界帧构建器
/// 每个 tick 组装一帧完整世界状态
/// 写入历史环，交由会话发送
/// 同时为客户端补发请求提供历史帧和全量基线
/// </summary>
internal sealed class WorldFrameBuilder
{
    /// <summary>
    /// 发送间隔秒数，对应 30Hz
    /// </summary>
    private const double SEND_INTERVAL_SECONDS = 1.0 / 30.0;

    /// <summary>
    /// 广播历史帧上限
    /// </summary>
    private const int MAX_HISTORY = 128;

    private static readonly ILogger Logger = Log.ForContext("SourceContext", "WorldFrameBuilder");

    private readonly ServerWorld world;
    private readonly EntityFrameBuilder entityBuilder;
    private readonly List<WorldFrame> history = [];
    private double accumulator;

    internal WorldFrameBuilder(ServerWorld world)
    {
        this.world = world;
        this.entityBuilder = new(world.Entities, world.Mobs.Replication, world.Loot,
            world.Doors, world.ItemDrops, world.Heroes.Visuals);
    }

    internal IReadOnlyList<WorldFrame> History => this.history;
    public int Epoch => this.world.Epoch;
    public long Sequence { get; private set; } = -1;

    /// <summary>
    /// 已构建并提交的帧数
    /// </summary>
    public int BuiltFrames { get; private set; }

    /// <summary>
    /// 补发请求服务次数
    /// </summary>
    public int BundleServed { get; private set; }

    /// <summary>
    /// 重同步服务次数
    /// </summary>
    public int ResyncServed { get; private set; }

    /// <summary>
    /// 按发送间隔采集完整世界帧，成功后提交事件。
    /// </summary>
    public WorldFrame? Build(double dt, long serverTimeMs)
    {
        this.accumulator += dt;
        var accumulatorBelowSendIntervalSeconds = this.accumulator < SEND_INTERVAL_SECONDS;
        if (accumulatorBelowSendIntervalSeconds)
        {
            return null;
        }

        this.accumulator -= SEND_INTERVAL_SECONDS;

        return this.BuildFrame(serverTimeMs);
    }

    /// <summary>
    /// 按序号范围获取历史帧
    /// </summary>
    public WorldFrameBundle GetFrames(WorldFrameRangeRequest request, long serverTimeMs)
    {
        if (request == null
            || request.ToSequence < request.FromSequence
            || this.history.Count == 0)
        {
            this.ResyncServed++;
            return new WorldFrameBundle { Resync = this.BuildResync(serverTimeMs) };
        }

        var first = this.history[0].Sequence;
        var last = this.history[^1].Sequence;

        var fromSequenceBelowFirstOrToSequenceExceedsLast = request.FromSequence < first || request.ToSequence > last;
        if (fromSequenceBelowFirstOrToSequenceExceedsLast)
        {
            this.ResyncServed++;
            var available = this.history
                .Where(f => f.Sequence >= request.FromSequence && f.Sequence <= request.ToSequence)
                .ToList();
            return new WorldFrameBundle
            {
                Frames = available,
                Resync = this.BuildResync(serverTimeMs),
            };
        }

        this.BundleServed++;
        var start = (int)(request.FromSequence - first);
        var count = (int)(request.ToSequence - request.FromSequence + 1);
        return new WorldFrameBundle { Frames = this.history.GetRange(start, count) };
    }

    /// <summary>
    /// 构建全量世界基线
    /// </summary>
    public WorldResync BuildResync(long serverTimeMs)
    {
        var entities = this.entityBuilder.BuildResync(serverTimeMs);

        return new WorldResync
        {
            Epoch = this.Epoch,
            Sequence = this.Sequence,
            ServerTimeMs = serverTimeMs,
            Heroes = [.. this.world.ClientFrames.GetActiveHeroDynamics(includeAnimationChanges: false)],
            Spawns = this.world.ClientFrames.GetAllSpawns(),
            Entities = entities.Entities,
            EntitySpawns = entities.Spawned,
            AreaAffects = this.world.Areas.Collect(serverTimeMs),
            LootAwards = this.world.Loot.Pickup.CollectPendingAwards(),
            BrokenGoldNuggets = this.world.Loot.CollectBrokenGoldNuggets(),
            ItemDropAwards = this.world.ItemDrops.CollectPendingAwards(),
            ProcessedMobDamageCommands = this.world.Heroes.SnapshotMobDamageCommands(),
        };
    }

    public void Clear()
    {
        this.history.Clear();
        this.accumulator = 0;
    }

    /// <summary>
    /// 采集当前世界的实体、事件和拾取奖励。
    /// </summary>
    private WorldFrame BuildFrame(long serverTimeMs)
    {
        this.world.Heroes.SyncEquipment();

        var entities = this.entityBuilder.Collect(serverTimeMs);
        var frame = new WorldFrame
        {
            Epoch = this.Epoch,
            Sequence = this.Sequence + 1,
            ServerTimeMs = serverTimeMs,
            Heroes = [.. this.world.ClientFrames.GetActiveHeroDynamics()],
            Spawned = this.world.ClientFrames.GetSpawnChanges(),
            Despawned = this.world.ClientFrames.GetRemoved(),
            Entities = entities.Entities,
            SpawnedEntities = entities.Spawned,
            DespawnedEntities = entities.Despawned,
            HeroEvents = this.world.Heroes.Events.PeekEvents(),
            AreaAffects = this.world.Areas.Collect(serverTimeMs),
            EntityEvents = [.. this.world.Mobs.Events.Peek()],
            LootAwards = this.world.Loot.Pickup.CollectPendingAwards(),
            BrokenGoldNuggets = this.world.Loot.CollectBrokenGoldNuggets(),
            ItemDropAwards = this.world.ItemDrops.CollectPendingAwards(),
            ProcessedMobDamageCommands = this.world.Heroes.SnapshotMobDamageCommands(),
        };

        // Native reads finish before any queue is consumed.
        this.entityBuilder.Commit(entities);
        this.world.ClientFrames.CommitChanges(frame.Spawned.Count, frame.Despawned.Count);
        this.world.Heroes.Events.CommitEvents(frame.HeroEvents.Count);
        this.world.Mobs.Events.Commit(frame.EntityEvents.Count);
        this.Sequence = frame.Sequence;
        this.BuiltFrames++;

        var builtFramesMatches1 = this.BuiltFrames == 1;
        if (builtFramesMatches1)
        {
            Logger.Information(
                "First world frame emitted: epoch={Epoch} seq={Sequence} heroes={Heroes}",
                this.Epoch, this.Sequence, frame.Heroes.Count);
        }

        this.history.Add(frame);
        var isHistoryOverCapacity = this.history.Count > MAX_HISTORY;
        if (isHistoryOverCapacity)
        {
            this.history.RemoveRange(0, this.history.Count - MAX_HISTORY);
        }

        return frame;
    }
}
