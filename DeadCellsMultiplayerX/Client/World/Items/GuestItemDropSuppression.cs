namespace DeadCellsMultiplayerX.Client.World.Items;

using dc.en.inter;
using dc.hl.types;
using dc.level;
using dc.pr;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Engine.Adapters.Entities;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Death;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using Hook_Mob = dc.en.Hook_Mob;
using Mob = dc.en.Mob;

internal sealed class GuestItemDropSuppression(GuestGameSession session) : ScopedEventReceiver, IOnMobDying
{
    private readonly NativeDropCapture<ItemDrop> capture = new();

    public void RegisterHooks(HookGroup hooks)
    {
        this.capture.RegisterHooks(hooks);
        hooks.Subscribe(
            () => Hook_Level.attachRoomLoots += this.Hook_Level_attachRoomLoots,
            () => Hook_Level.attachRoomLoots -= this.Hook_Level_attachRoomLoots
        );
        hooks.Subscribe(
            () => Hook_Level.initReload += this.Hook_Level_initReload,
            () => Hook_Level.initReload -= this.Hook_Level_initReload
        );
        hooks.Subscribe(
            () => Hook_Mob.dropLoot += this.Hook_Mob_dropLoot,
            () => Hook_Mob.dropLoot -= this.Hook_Mob_dropLoot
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

    void IOnMobDying.OnMobDying(MobDeathContext death)
    {
        if (this.IsDisposed || session.ClientWorld?.GetMobNetId(death.Mob) is not > 0)
        {
            return;
        }

        death.CaptureEquipmentDrops(this.capture, drop =>
        {
            if (!this.IsDisposed && !session.IsDisposed && NativeItemDrop.IsSharedEquipment(drop))
            {
                drop.destroy();
            }
        });
    }

    private void Hook_Mob_dropLoot(Hook_Mob.orig_dropLoot orig, Mob self)
    {
        var level = self._level;
        var first = level?.newLoots?.length ?? 0;
        var replicated = session.ClientWorld?.GetMobNetId(self) is > 0;
        orig(self);
        if (replicated && !session.IsDisposed)
        {
            NativeDropQueue.RemoveMatching(level, first, NativeItemDrop.IsDelayedEquipment);
        }
    }

    private sealed class RoomEquipmentPlacementScope : IDisposable
    {
        private readonly List<(Room Room, ArrayObj Placements)> originalPlacements = [];

        public void RemoveSharedEquipment(LevelMap map)
        {
            var rooms = map.rooms;
            for (var i = 0; i < rooms.length; i++)
            {
                if (rooms.getDyn(i) is not Room { loots: { } original } room || !NativeRoomItemDrops.IsSharedRoom(room))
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
