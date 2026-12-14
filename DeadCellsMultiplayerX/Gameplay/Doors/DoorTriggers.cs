namespace DeadCellsMultiplayerX.Gameplay.Doors;

using dc;
using dc.en;
using dc.en.inter;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Gameplay.Levels;

internal static class DoorTriggers
{
    public static Hero? GetHero(Entity? by) => by switch
    {
        Hero hero => hero,
        Homunculus head => head.sourceSkill?.hero,
        _ => null,
    };

    public static DoorTriggerKey? GetOneShotKey(Interactive? source) => source switch
    {
        PressurePlate { multiUse: false } plate =>
            new(DoorTriggerKind.PressurePlate, plate.cx, plate.cy, plate.triggerId?.ToString()),
        HiddenTrigger { genericEventId: null } trigger =>
            new(DoorTriggerKind.HiddenTrigger, trigger.cx, trigger.cy, trigger.triggerId?.ToString()),
        _ => null,
    };

    public static Interactive? Resolve(Level level, DoorTriggerKey key)
        => level.IncludingSaved<Interactive>().FirstOrDefault(source => GetOneShotKey(source) == key);

    public static void ActivateIfReady(Interactive source, Entity by)
    {
        switch (source)
        {
            case PressurePlate { active: true } plate:
                plate.trigger(by);
                break;
            case HiddenTrigger { used: false } trigger:
                trigger.trigger(by);
                break;
        }
    }

    public static void MarkConsumed(Interactive source)
    {
        switch (source)
        {
            case PressurePlate plate when plate.active:
                plate.active = false;
                plate.removeAllLights(false);
                break;
            case HiddenTrigger trigger:
                trigger.used = true;
                break;
        }
    }
}
