namespace DeadCellsMultiplayerX.Server.Session.World.Replication.Entities;

using dc.pr;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Gameplay.Levels;

/// <summary>
/// 服务端通用实体注册表
/// 负责 NetId 分配、生成数据缓存与生命周期标记
/// </summary>
internal sealed class ServerEntityRegistry
{
    private readonly Dictionary<uint, ServerEntityEntry> byId = [];
    private readonly Dictionary<object, uint> byNative =
        [with(ReferenceEqualityComparer.Instance)];
    private readonly Dictionary<uint, EntityDespawn> removed = [];
    private uint nextId = 1;

    public int Count => this.byId.Count;

    public IReadOnlyCollection<ServerEntityEntry> Entries => this.byId.Values;

    /// <summary>
    /// 注册实体，同一原生实体只分配一次 NetId
    /// </summary>
    public uint Register(
        EntityKind kind, object native, object? descriptor, Level? level)
    {
        if (native == null)
        {
            return 0;
        }

        if (this.byNative.TryGetValue(native, out var existing))
        {
            if (this.byId.TryGetValue(existing, out var entry))
            {
                var hasDescriptor = descriptor != null;
                if (hasDescriptor)
                {
                    entry.Descriptor = descriptor;
                }

                UpdateLevel(entry, level);
            }

            return existing;
        }

        var netId = this.nextId++;
        var newEntry = new ServerEntityEntry
        {
            NetId = netId,
            Kind = kind,
            Native = native,
            Descriptor = descriptor,
            Spawn = new EntitySpawn { NetId = netId, Kind = kind },
        };

        this.byId[netId] = newEntry;
        this.byNative[native] = netId;
        UpdateLevel(newEntry, level);
        return netId;
    }

    /// <summary>
    /// 移除实体并记录移除原因
    /// </summary>
    public void Remove(object native, EntityDespawnReason reason)
    {
        if (native == null)
        {
            return;
        }

        if (!this.byNative.TryGetValue(native, out var netId))
        {
            return;
        }

        this.byNative.Remove(native);
        if (!this.byId.Remove(netId, out var entry))
        {
            return;
        }

        if (entry.SpawnBroadcast)
        {
            this.removed[netId] = new EntityDespawn
            {
                NetId = netId,
                Kind = entry.Kind,
                Reason = reason,
            };
        }
    }

    public bool TryGetNetId(object native, out uint netId)
    {
        if (native != null && this.byNative.TryGetValue(native, out netId))
        {
            return true;
        }

        netId = 0;
        return false;
    }

    public bool TryGet(uint netId, out ServerEntityEntry entry)
        => this.byId.TryGetValue(netId, out entry!);

    public List<EntityDespawn> GetRemoved() => [.. this.removed.Values];

    public void CommitRemoved(IReadOnlyList<EntityDespawn> despawned)
    {
        foreach (var entry in despawned)
        {
            this.removed.Remove(entry.NetId);
        }
    }

    /// <summary>
    /// 从实体或关卡刷新关卡信息
    /// </summary>
    public static void UpdateLevel(ServerEntityEntry entry, Level? level)
    {
        var target = level ?? (entry.Native as dc.Entity)?._level;
        if (target == null)
        {
            return;
        }

        entry.Spawn.LevelId = target.map?.id?.ToString() ?? entry.Spawn.LevelId;
        entry.Spawn.SubLevelIndex = target.GetSubLevelIndex();
    }

    /// <summary>
    /// 释放世界引用
    /// </summary>
    public void Clear()
    {
        this.byId.Clear();
        this.byNative.Clear();
        this.removed.Clear();
    }
}
