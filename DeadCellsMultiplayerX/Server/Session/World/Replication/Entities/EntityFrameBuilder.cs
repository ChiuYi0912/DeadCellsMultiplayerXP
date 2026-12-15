namespace DeadCellsMultiplayerX.Server.Session.World.Replication.Entities;

using DeadCellsMultiplayerX.Contracts.Entities;

using Serilog;

internal sealed class EntityFrameBuilder(
    ServerEntityRegistry registry,
    params IEntitySnapshotSource[] sources)
{
    private static readonly ILogger Logger = Log.ForContext("SourceContext", "EntityFrameBuilder");

    private readonly ServerEntityRegistry registry = registry;
    private readonly Dictionary<EntityKind, IEntitySnapshotSource> handlers = sources.ToDictionary(source => source.Kind);

    /// <summary>
    /// 采集本 tick 的生成、状态与移除数据
    /// </summary>
    public EntityFrameSnapshot Collect(long serverTimeMs)
    {
        var result = new EntityFrameSnapshot();

        foreach (var entry in this.registry.Entries)
        {
            if (!this.handlers.TryGetValue(entry.Kind, out var handler))
            {
                Logger.Debug(
                    "No entity handler for kind={Kind} netId={NetId}",
                    entry.Kind, entry.NetId);
                continue;
            }

            if (!handler.IsAlive(entry))
            {
                continue;
            }

            var isSpawnUnavailable = !entry.SpawnSerialized && !handler.TryPrepareSpawn(entry);
            if (isSpawnUnavailable)
            {
                continue;
            }

            if (!entry.SpawnBroadcast)
            {
                result.Spawned.Add(entry.Spawn);
            }

            var dynamicState = handler.BuildDynamic(entry, serverTimeMs);
            if (dynamicState != null)
            {
                result.Entities.Add(dynamicState);
            }
        }

        result.Despawned.AddRange(this.registry.GetRemoved());

        return result;
    }

    /// <summary>
    /// 世界帧成功构建后，确认生成和移除数据
    /// </summary>
    public void Commit(EntityFrameSnapshot result)
    {
        foreach (var spawn in result.Spawned)
        {
            if (this.registry.TryGet(spawn.NetId, out var entry))
            {
                entry.SpawnBroadcast = true;
            }
        }
        this.registry.CommitRemoved(result.Despawned);
    }

    /// <summary>
    /// 构建全量重同步数据
    /// </summary>
    public EntityFrameSnapshot BuildResync(long serverTimeMs)
    {
        var result = new EntityFrameSnapshot();

        foreach (var entry in this.registry.Entries)
        {
            if (!this.handlers.TryGetValue(entry.Kind, out var handler))
            {
                continue;
            }

            if (!handler.IsAlive(entry))
            {
                continue;
            }

            var isSpawnStillUnavailable = !entry.SpawnSerialized && !handler.TryPrepareSpawn(entry);
            if (isSpawnStillUnavailable)
            {
                continue;
            }

            result.Spawned.Add(entry.Spawn);

            var dynamicState = handler.BuildDynamic(entry, serverTimeMs);
            if (dynamicState != null)
            {
                dynamicState.Animation = dynamicState.Animation?.CurrentOnly();
                result.Entities.Add(dynamicState);
            }
        }

        return result;
    }
}
