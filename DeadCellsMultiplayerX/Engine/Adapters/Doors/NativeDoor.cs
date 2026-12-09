namespace DeadCellsMultiplayerX.Engine.Adapters.Doors;

using dc;
using dc.en.inter;
using dc.en.inter.door;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Engine.Serialization;

internal static class NativeDoor
{
    public static bool IsSupported(Door door)
        => door is BasicDoor or LockedDoor or MoneyDoor or BossDoor or TimedDoor or BankMoneyCheckDoor or ATDoor
            || (door is TriggeredDoor triggered && !IsCavernPassage(triggered));

    private static bool IsCavernPassage(TriggeredDoor door)
        => door._level?.map?.getRoomAt(door.cx, door.cy)?.rTemplate?.ToString() == "CemCavernExit";

    public static byte[] Serialize(Door door)
    {
        var level = door._level;
        var team = door._team;
        var lastHitHero = door.lastHitHero;
        var parent = door.parent;
        try
        {
            door._level = null;
            door._team = null;
            door.lastHitHero = null;
            door.parent = null;
            return GameDataSerializer.Serialize(door);
        }
        finally
        {
            door._level = level;
            door._team = team;
            door.lastHitHero = lastHitHero;
            door.parent = parent;
        }
    }

    public static DoorState Capture(Door door)
        => new(door._closed, door.locked, door.broken, door._breakable, door.life, door.dir,
            (byte)System.Math.Round(System.Math.Clamp(door.openFactor, 0, 1) * byte.MaxValue),
            (door as BankMoneyCheckDoor)?.totalRepaidAmount ?? 0, (door as TimedDoor)?.frozenTime);

    public static bool Deserialize(Level level, Door door)
    {
        var x = door.cx;
        var y = door.cy;
        var map = level.map;
        if (map == null || door.destroyed || door._level != null || !IsSupported(door)
            || x < 0 || x >= map.wid || y < 2 || y >= map.hei)
        {
            return false;
        }

        door.set_level(level);
        door.set_team(level.teamMob);
        door.preDeserialize();
        door.onReload();
        door.applyCollisions();
        if (door.broken)
        {
            door.applyPermanentlyOpen();
        }

        if (door is LockedDoor locked)
        {
            new LockedDoorButton(level, x - 1, y - 1, locked).init();
            new LockedDoorButton(level, x + 1, y - 1, locked).init();
        }

        door.postDeserialize();
        return true;

    }

    public static void Apply(Door door, DoorState state, bool animate = true)
    {
        var wasBroken = door.broken;
        var closed = state.Closed && !state.Broken;
        var openness = state.Openness / (double)byte.MaxValue;
        door.locked = state.Locked;
        door.broken = state.Broken;
        door.life = state.Life;
        if (door._breakable != state.Breakable)
        {
            door.set_breakable(state.Breakable);
        }

        if (door._closed != closed)
        {
            if (!animate || state.Broken || wasBroken)
            {
                door.set_closed(closed);
            }
            else if (closed)
            {
                door.close(default);
            }
            else
            {
                door.open(state.Direction, null, openness);
            }
        }

        door.dir = state.Direction;
        door.openFactor = openness;
        if (!animate || state.Broken)
        {
            door.fxOpenFactor = openness;
        }
        if (state.Broken && !wasBroken)
        {
            door.applyPermanentlyOpen();
        }

        if (door is BankMoneyCheckDoor bank)
        {
            bank.totalRepaidAmount = state.Repaid;
        }
        if (door is TimedDoor timed)
        {
            timed.frozenTime = state.FrozenTime;
        }
        door.updateDoorSkin();
    }

    public static void Destroy(Door door)
    {
        var level = door._level;
        if (door is LockedDoor && level != null)
        {
            foreach (var button in GetButtons(level, door).ToArray())
            {
                button.destroy();
            }
        }
        if (level?.map != null && door._closed)
        {
            door.set_closed(false);
            door.updateLightBlocking();
        }
        door.destroy();
    }

    public static IEnumerable<Door> GetDoors(Level level) => GetLevelEntities<Door>(level).Where(IsSupported);

    public static IEnumerable<LockedDoorButton> GetButtons(Level level, Door door)
        => GetLevelEntities<LockedDoorButton>(level).Where(button => button.door?.HashlinkPointer == door.HashlinkPointer);

    internal static IEnumerable<T> GetLevelEntities<T>(Level level) where T : Entity
    {
        var seen = new HashSet<nint>();
        foreach (var entities in new[] { level.savedEntities, level.entities, level.qTreeEntities })
        {
            if (entities == null)
            {
                continue;
            }
            for (var i = 0; i < entities.length; i++)
            {
                if (entities.getDyn(i) is T entity && !entity.destroyed && seen.Add(entity.HashlinkPointer))
                {
                    yield return entity;
                }
            }
        }
    }
}
