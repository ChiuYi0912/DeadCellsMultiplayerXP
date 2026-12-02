namespace DeadCellsMultiplayerX.Engine.Adapters.Mobs.Death;

using dc.en;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using ModCore.Events;
using Serilog;

internal static class MobDeathHooks
{
    private static readonly ILogger Logger = Log.ForContext(typeof(MobDeathHooks));

    public static void Register(HookGroup hooks)
        => hooks.Subscribe(
            () => Hook_Mob.onDie += Hook_Mob_onDie,
            () => Hook_Mob.onDie -= Hook_Mob_onDie
        );

    private static void Hook_Mob_onDie(Hook_Mob.orig_onDie orig, Mob self)
    {
        var suppression = EventSystem.BroadcastEvent<IOnMobDeathRequested, Mob, bool>(self);
        if (suppression.HasValue && suppression.Value)
        {
            return;
        }

        var death = new MobDeathContext(self);
        EventSystem.BroadcastEvent<IOnMobDying, MobDeathContext>(death);

        if (RunNativeDeath(orig, death))
        {
            EventSystem.BroadcastEvent<IOnMobDied, Mob>(self);
        }
    }

    private static bool RunNativeDeath(Hook_Mob.orig_onDie orig, MobDeathContext death)
    {
        var (game, hero) = death.HeroContext;
        using var heroScope = game is null ? null : HeroContextScope.Enter(game, hero);
        var originalReturned = false;

        using var equipment = death.BeginEquipmentCapture();
        using (var resources = death.BeginResourceCapture())
        {
            orig(death.Mob);
            originalReturned = true;
            resources?.NotifyCreated();
        }

        equipment?.NotifyCreated();


        return originalReturned;
    }
}
