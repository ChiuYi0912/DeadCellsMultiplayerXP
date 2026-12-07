namespace DeadCellsMultiplayerX.Client.World.Items;

using dc.en.inter;
using dc.hl.types;
using dc.level;
using dc.pr;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;

internal sealed class GuestItemDropSuppression(GuestGameSession session)
{
    public void RegisterHooks(HookGroup hooks)
    {
        hooks.Subscribe(
            () => Hook_Level.attachRoomLoots += this.Hook_Level_attachRoomLoots,
            () => Hook_Level.attachRoomLoots -= this.Hook_Level_attachRoomLoots
        );
        hooks.Subscribe(
            () => Hook_Level.initReload += this.Hook_Level_initReload,
            () => Hook_Level.initReload -= this.Hook_Level_initReload
        );
    }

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

    private void Hook_Level_initReload(Hook_Level.orig_initReload orig, Level self)
    {
        if (!session.IsDisposed)
        {
            var roomItems = new NativeRoomItemDrops(self.map);
            var saved = self.savedEntities;
            for (var i = saved.length - 1; i >= 0; i--)
            {
                if (saved.getDyn(i) is ItemDrop drop && roomItems.Contains(drop))
                {
                    saved.splice(i, 1);
                }
            }
        }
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
                if (original == null || !NativeRoomItemDrops.IsSharedRoom(room))
                {
                    continue;
                }

                ArrayObj? remaining = null;
                for (var j = original.length - 1; j >= 0; j--)
                {
                    if (original.getDyn(j) is RoomLoot.FreeItem placement
                        && NativeRoomItemDrops.IsSharedPlacement(map, room, placement))
                    {
                        remaining ??= original.copy();
                        remaining.splice(j, 1);
                    }
                }

                if (remaining != null)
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
