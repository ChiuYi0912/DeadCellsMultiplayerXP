namespace DeadCellsMultiplayerX.Server.Session.World.Mobs;

using dc.hl.types;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Gameplay.Animation;
using DeadCellsMultiplayerX.Gameplay.Entities;
using DeadCellsMultiplayerX.Gameplay.Serialization;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Entities;
using ModCore.Utilities;
using EntityMob = dc.en.Mob;
using LevelMob = dc.level.Mob;

/// <summary>
/// Mob 类型的服务端采集处理器
/// </summary>
internal sealed class ServerMobReplication(Func<long> getTime) : IEntitySnapshotSource, IDisposable
{
    private readonly AnimationRecorder animation = new(getTime);

    public EntityKind Kind => EntityKind.Mob;

    public void Dispose() => this.animation.Dispose();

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
