namespace DeadCellsMultiplayerX.Server.World.Mobs.Replication;

using dc.hl.types;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Animation;
using DeadCellsMultiplayerX.Gameplay.Entities;
using DeadCellsMultiplayerX.Gameplay.Serialization;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using ModCore.Utilities;
using EntityMob = dc.en.Mob;
using LevelMob = dc.level.Mob;

/// <summary>
/// Mob 类型的服务端采集处理器
/// 保留原有 hxbit 关卡描述序列化与动态状态组装逻辑
/// </summary>
internal sealed class ServerMobEntityHandler(Func<long> getTime) : IServerEntityKindHandler, IDisposable
{
    private readonly AnimationRecorder animation = new(getTime);
    private readonly HookGroup hooks = new();

    public EntityKind Kind => EntityKind.Mob;

    public void RegisterHooks() => this.animation.RegisterHooks(this.hooks);

    public void Dispose()
    {
        this.animation.Clear();
        this.hooks.Dispose();
    }

    public bool IsAlive(ServerEntityEntry entry)
        => entry.Native is EntityMob { destroyed: false, onDieDone: false };

    public bool TryPrepareSpawn(ServerEntityEntry entry)
    {
        if (entry.SpawnSerialized)
        {
            return true;
        }

        if (entry.Native is not EntityMob mob || mob.destroyed)
        {
            return false;
        }

        if (entry.Descriptor is not LevelMob descriptor)
        {
            return false;
        }

        // 等待实体初始化完成后再序列化
        var isMobSpawnIncomplete = !mob.initDone || mob.spr == null;
        if (isMobSpawnIncomplete)
        {
            return false;
        }

        entry.Spawn.EntityData = SerializeSpawnDescriptor(descriptor);

        ServerEntityRegistry.UpdateLevel(entry, mob._level);
        entry.SpawnSerialized = true;
        return true;
    }

    private static byte[] SerializeSpawnDescriptor(LevelMob descriptor)
    {
        var loot = descriptor.loots;
        var flawlessLoot = descriptor.flawlessLoots;
        var empty = (ArrayObj)ArrayUtils.CreateDyn().array;
        try
        {
            descriptor.loots = empty;
            descriptor.flawlessLoots = empty;
            return GameDataSerializer.Serialize(descriptor);
        }
        finally
        {
            descriptor.loots = loot;
            descriptor.flawlessLoots = flawlessLoot;
        }
    }

    public EntityDynamic? BuildDynamic(ServerEntityEntry entry, long serverTimeMs)
    {
        if (entry.Native is not EntityMob mob)
        {
            return null;
        }

        var serverSec = serverTimeMs / 1000.0;
        var affects = CollectAffects(
            mob, serverSec, mob.cd?.baseFps ?? 60.0);

        var dyn = new EntityDynamic
        {
            NetId = entry.NetId,
            Kind = EntityKind.Mob,
            Pos = new PosVector(
                mob.cx, mob.cy, mob.xr, mob.yr, mob.dir,
                mob.dx, mob.dy, mob.bdx, mob.bdy),
            Life = mob.life,
            MaxLife = mob.maxLife,
            LevelId = entry.Spawn.LevelId,
            SubLevelIndex = entry.Spawn.SubLevelIndex,
            Affects = affects,
        };

        if (mob.spr != null)
        {
            var level = new LevelKey(dyn.LevelId, dyn.SubLevelIndex);
            dyn.Animation = this.animation.Capture(mob.spr, level, serverTimeMs);
        }

        return dyn;
    }

    /// <summary>
    /// 采集服务端原生 affect 并按身份去重
    /// </summary>
    private static List<AffectEntry> CollectAffects(
        EntityMob mob, double serverSec, double baseFps)
    {
        var collected = AffectCodec.Collect(mob, serverSec, baseFps);
        var collectedCountBelow2 = collected.Count < 2;
        if (collectedCountBelow2)
        {
            return collected;
        }

        HashSet<AffectKey> seen = [];
        List<AffectEntry> result = [with(collected.Count)];

        foreach (var entry in collected)
        {
            if (entry == null)
            {
                continue;
            }

            if (seen.Add(entry.Key))
            {
                result.Add(entry);
            }
        }

        return result;
    }
}
