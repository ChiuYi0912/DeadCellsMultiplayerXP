namespace DeadCellsMultiplayerX.Engine.Adapters.Items;

using dc.en.inter;
using dc.level;
using ModCore.Utilities;

internal sealed class NativeRoomItemDrops
{
    private const int WallOrHidden = 1 | 128;
    private readonly HashSet<nint> itemPointers = [];
    private readonly HashSet<int> permanentIds = [];

    public NativeRoomItemDrops(LevelMap map)
    {
        var rooms = map.rooms;
        for (var i = 0; i < rooms.length; i++)
        {
            if (rooms.getDyn(i) is not Room { loots: { } placements } room || !IsSharedRoom(room))
            {
                continue;
            }

            for (var j = 0; j < placements.length; j++)
            {
                if (placements.getDyn(j) is RoomLoot.FreeItem placement && IsSharedPlacement(map, room, placement))
                {
                    var item = placement.Param2;
                    this.itemPointers.Add(item.HashlinkPointer);
                    if (item.permanentId != 0)
                    {
                        this.permanentIds.Add(item.permanentId);
                    }
                }
            }
        }
    }

    // A saved drop can have moved, and native initItem can clone a legendary variant with the same permanent ID.
    public bool Contains(ItemDrop drop)
        => drop is { destroyed: false, isNew: true, inArmory: false, pickLocked: false, wasHidden: false, item: { } item }
            && NativeItemDrop.IsEquipment(item)
            && (this.itemPointers.Contains(item.HashlinkPointer) || this.permanentIds.Contains(item.permanentId));

    public static bool IsSharedRoom(Room room)
        => room.rType?.ToString() is not ("Entrance" or "MultiTreasure" or "ScoringTreasure")
            && room.rTemplate?.ToString() is not ("PrisonArmory" or "DebugArmory" or "TrainingArmory");

    public static bool IsSharedPlacement(LevelMap map, Room room, RoomLoot.FreeItem placement)
        => placement is { Param3: false, Param2: { } item }
            && NativeItemDrop.IsEquipment(item)
            && IsExposedTile(map, placement.Param0, placement.Param1)
            && !room.hasMarkerAt("FixedBlueprint".AsHaxeString(), placement.Param0, placement.Param1);

    private static unsafe bool IsExposedTile(LevelMap map, int cx, int cy)
    {
        if (cx < 0 || cx >= map.wid || cy < 0 || cy >= map.hei || map.collisions is not { } collisions)
        {
            return false;
        }

        var index = (cy * map.wid) + cx;
        return (uint)index < (uint)collisions.length && (((int*)collisions.bytes)[index] & WallOrHidden) == 0;
    }
}
