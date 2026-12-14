namespace DeadCellsMultiplayerX.Client.World.Items;

using dc.hl.types;
using dc.level;
using dc.pr;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Items;

internal sealed class GuestItemDropSuppression(GuestGameSession session)
{
    public void RegisterHooks(HookGroup hooks)
        => hooks.Subscribe(
            () => Hook_Level.attachRoomLoots += this.Hook_Level_attachRoomLoots,
            () => Hook_Level.attachRoomLoots -= this.Hook_Level_attachRoomLoots
        );

    private void Hook_Level_attachRoomLoots(Hook_Level.orig_attachRoomLoots orig, Level self)
    {
        if (session.IsDisposed)
        {
            orig(self);
            return;
        }

        using var placements = new RoomEquipmentPlacementScope();
        placements.RemoveSharedEquipment(self.map);
        orig(self);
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
