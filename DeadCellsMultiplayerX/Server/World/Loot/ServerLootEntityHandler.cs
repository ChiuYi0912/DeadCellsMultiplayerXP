namespace DeadCellsMultiplayerX.Server.World.Loot;

using dc;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using MessagePack;
using NativePickup = dc.en.Loot;

internal sealed class ServerLootEntityHandler : IServerEntityKindHandler
{
    public EntityKind Kind => EntityKind.Loot;

    public bool IsAlive(ServerEntityEntry entry) => entry.Native is Entity { destroyed: false };

    public bool TryPrepareSpawn(ServerEntityEntry entry)
    {
        if (entry.Native is not Entity { destroyed: false, initDone: true } entity
            || entry.Descriptor is not ServerLootState data)
        {
            return false;
        }

        ServerEntityRegistry.UpdateLevel(entry, entity._level);
        entry.Spawn.EntityData = MessagePackSerializer.Serialize(data.Spawn);
        entry.SpawnSerialized = true;
        return true;
    }

    public EntityDynamic? BuildDynamic(ServerEntityEntry entry, long serverTimeMs)
    {
        if (entry.Native is not Entity entity)
        {
            return null;
        }
        var assignment = (entry.Descriptor as ServerLootState)?.Assignment;
        return new EntityDynamic
        {
            NetId = entry.NetId,
            Kind = EntityKind.Loot,
            LevelId = entry.Spawn.LevelId,
            SubLevelIndex = entry.Spawn.SubLevelIndex,
            Pos = new PosVector(entity.cx, entity.cy, entity.xr, entity.yr, entity.dir,
                entity.dx, entity.dy, entity.bdx, entity.bdy),
            LootMagnet = assignment != null
                ? new LootMagnetState(assignment.Target.OwnerGuid, assignment.Revision,
                    entity is NativePickup { magneting: true })
                : null,
        };
    }
}
