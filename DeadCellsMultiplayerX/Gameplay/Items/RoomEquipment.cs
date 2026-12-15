namespace DeadCellsMultiplayerX.Gameplay.Items;

using dc.hl.types;
using dc.en.inter;
using dc.level;
using ModCore.Utilities;

internal sealed class RoomEquipment
{
    private const int WallOrHidden = 1 | 128;
    private readonly HashSet<nint> itemPointers = [];
    private readonly HashSet<int> permanentIds = [];

    public RoomEquipment(LevelMap map)
    {
        var rooms = map.rooms;
        for (var i = 0; i < rooms.length; i++)
        {
            if (rooms.getDyn(i) is not Room room)
            {
                continue;
            }

            var placements = room.loots;
            if (placements is null || !IsSharedRoom(room))
            {
                continue;
            }

            for (var j = 0; j < placements.length; j++)
            {
                if (placements.getDyn(j) is RoomLoot.FreeItem placement && IsSharedPlacement(map, room, placement))
                {
                    var item = placement.Param2;
                    this.itemPointers.Add(item.HashlinkPointer);
                    var permanentIdIsNonzero = item.permanentId != 0;
                    if (permanentIdIsNonzero)
                    {
                        this.permanentIds.Add(item.permanentId);
                    }
                }
            }
        }
    }

    public bool Contains(ItemDrop drop)
    {
        var cannotContains = drop.destroyed || !drop.isNew || drop.pickLocked || drop.wasHidden || !EquipmentDrops.IsSharedEquipment(drop);
        if (cannotContains)
        {
            return false;
        }

        var item = drop.item;
        return this.itemPointers.Contains(item.HashlinkPointer) || this.permanentIds.Contains(item.permanentId);
    }

    public static bool IsSharedRoom(Room room)
        => room.rType?.ToString() is not ("Entrance" or "MultiTreasure" or "ScoringTreasure")
            && room.rTemplate?.ToString() is not ("PrisonArmory" or "DebugArmory" or "TrainingArmory");

    public static bool IsSharedPlacement(LevelMap map, Room room, RoomLoot.FreeItem placement)
    {
        if (placement is null || placement.Param3)
        {
            return false;
        }

        var item = placement.Param2;
        return item is not null && EquipmentDrops.IsEquipment(item)
            && IsExposedTile(map, placement.Param0, placement.Param1)
            && !room.hasMarkerAt("FixedBlueprint".AsHaxeString(), placement.Param0, placement.Param1);
    }

    private static unsafe bool IsExposedTile(LevelMap map, int cx, int cy)
    {
        var cannotIsExposedTile = cx < 0 || cx >= map.wid || cy < 0 || cy >= map.hei;
        if (cannotIsExposedTile)
        {
            return false;
        }

        var collisions = map.collisions;
        if (collisions is null)
        {
            return false;
        }

        var index = (cy * map.wid) + cx;
        return (uint)index < (uint)collisions.length && (((int*)collisions.bytes)[index] & WallOrHidden) == 0;
    }

    internal static IDisposable ExcludeShared(LevelMap map)
    {
        var scope = new RoomEquipmentPlacementScope();
        scope.RemoveSharedEquipment(map);
        return scope;
    }

    private sealed class RoomEquipmentPlacementScope : IDisposable
    {
        private readonly List<(Room Room, ArrayObj Placements)> originalPlacements = [];

        public void RemoveSharedEquipment(LevelMap map)
        {
            var rooms = map.rooms;
            for (var i = 0; i < rooms.length; i++)
            {
                if (rooms.getDyn(i) is not Room room)
                {
                    continue;
                }
                var original = room.loots;
                if (original == null || !RoomEquipment.IsSharedRoom(room))
                {
                    continue;
                }

                ArrayObj? remaining = null;
                for (var j = original.length - 1; j >= 0; j--)
                {
                    var hasPlacementAndIsSharedPlacement = original.getDyn(j) is RoomLoot.FreeItem placement
                        && RoomEquipment.IsSharedPlacement(map, room, placement);
                    if (hasPlacementAndIsSharedPlacement)
                    {
                        remaining ??= original.copy();
                        remaining.splice(j, 1);
                    }
                }

                var hasRemaining = remaining != null;
                if (hasRemaining)
                {
                    this.originalPlacements.Add((room, original));
                    room.loots = remaining;
                }
            }
        }

        public void Dispose()
        {
            foreach (var (room, original) in this.originalPlacements)
            {
                room.loots = original;
            }
        }
    }
}
