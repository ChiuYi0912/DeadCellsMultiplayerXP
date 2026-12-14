namespace DeadCellsMultiplayerX.Gameplay.Doors;

using dc.en.inter;
using dc.en.inter.door;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Gameplay.Serialization;

internal static class DoorReplication
{
    private static bool IsSupported(Door door, Level? level)
        => door is BasicDoor or LockedDoor or MoneyDoor or BossDoor or TimedDoor or BankMoneyCheckDoor or ATDoor
            || (door is TriggeredDoor triggered && !IsCavernPassage(triggered, level));

    private static bool IsCavernPassage(TriggeredDoor door, Level? level)
        => level?.map?.getRoomAt(door.cx, door.cy)?.rTemplate?.ToString() == "CemCavernExit";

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

    public static bool Attach(Level level, Door door)
    {
        var x = door.cx;
        var y = door.cy;
        var map = level.map;
        var cannotAttach = map == null || door.destroyed || door._level != null || !IsSupported(door, level)
            || x < 0 || x >= map.wid || y < 2 || y >= map.hei;
        if (cannotAttach)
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

    public static void RestoreState(Door door, DoorState state, bool animate = true)
    {
        var wasBroken = door.broken;
        var closed = state.Closed && !state.Broken;
        var openness = state.Openness / (double)byte.MaxValue;
        door.locked = state.Locked;
        door.broken = state.Broken;
        door.life = state.Life;
        var breakableDiffersFromExpectedBreakable = door._breakable != state.Breakable;
        if (breakableDiffersFromExpectedBreakable)
        {
            door.set_breakable(state.Breakable);
        }

        var closedDiffersFromExpectedClosed = door._closed != closed;
        if (closedDiffersFromExpectedClosed)
        {
            var shouldRestoreWithoutAnimation = !animate || state.Broken || wasBroken;
            if (shouldRestoreWithoutAnimation)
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
        var shouldOpenWithoutAnimation = !animate || state.Broken;
        if (shouldOpenWithoutAnimation)
        {
            door.fxOpenFactor = openness;
        }
        var brokenAndNotWasBroken = state.Broken && !wasBroken;
        if (brokenAndNotWasBroken)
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
        var doorNow = door is LockedDoor;
        if (doorNow && level != null)
        {
            foreach (var button in GetButtons(level, door).ToArray())
            {
                button.destroy();
            }
        }
        var shouldUpdateLightBlocking = level?.map != null && door._closed;
        if (shouldUpdateLightBlocking)
        {
            door.set_closed(false);
            door.updateLightBlocking();
        }
        door.destroy();
    }

    public static IEnumerable<Door> GetDoors(Level level) => level.IncludingSaved<Door>().Where(door => IsSupported(door, level));

    private static IEnumerable<LockedDoorButton> GetButtons(Level level, Door door)
        => level.IncludingSaved<LockedDoorButton>().Where(button => button.door?.HashlinkPointer == door.HashlinkPointer);
}
