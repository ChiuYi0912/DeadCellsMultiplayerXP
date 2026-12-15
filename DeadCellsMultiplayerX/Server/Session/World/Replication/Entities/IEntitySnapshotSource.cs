namespace DeadCellsMultiplayerX.Server.Session.World.Replication.Entities;

using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;

internal interface IEntitySnapshotSource
{
    public EntityKind Kind { get; }

    /// <summary>
    /// 原生实体是否仍然存活并应参与同步
    /// </summary>
    public bool IsAlive(ServerEntityEntry entry);

    /// <summary>
    /// 序列化静态生成数据
    /// 返回 false 表示本帧还不能发布
    /// </summary>
    public bool TryPrepareSpawn(ServerEntityEntry entry);

    /// <summary>
    /// 构建每帧动态状态；null 表示本帧跳过
    /// </summary>
    public EntityDynamic? BuildDynamic(ServerEntityEntry entry, long serverTimeMs);
}
