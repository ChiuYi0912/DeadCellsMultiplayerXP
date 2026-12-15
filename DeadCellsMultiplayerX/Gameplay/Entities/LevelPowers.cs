namespace DeadCellsMultiplayerX.Gameplay.Entities;

using dc;
using dc.en;
using DeadCellsMultiplayerX.Engine;

internal static class LevelPowers
{
    internal static void Observe(HookGroup hooks)
    {
        hooks.Subscribe(
            () => Hook_Power.preUpdate += BeforeTick,
            () => Hook_Power.preUpdate -= BeforeTick);
        hooks.Subscribe(
            () => Hook_Power.update += Tick,
            () => Hook_Power.update -= Tick);
    }

    private static void BeforeTick(Hook_Power.orig_preUpdate orig, Power power)
    {
        if (HasOwnerInLevel(power))
        {
            orig(power);
        }
    }

    private static void Tick(Hook_Power.orig_update orig, Power power)
    {
        // A subclass can override preUpdate or detach from its owner during onDurationEnd.
        if (HasOwnerInLevel(power))
        {
            orig(power);
        }
    }

    private static bool HasOwnerInLevel(Power power)
    {
        var owner = power.owner;
        if (owner == null)
        {
            // Power.destroy also dereferences owner. Level.postUpdate will retire this orphan.
            power.destroyed = true;
            return false;
        }
        var levelIsMissing = owner._level == null;
        if (levelIsMissing)
        {
            power.destroy();
            return false;
        }
        return true;
    }

    public static void DestroyOwnedBy(Hero hero)
    {
        var powers = hero._level?.powers;
        if (powers == null)
        {
            return;
        }
        for (var i = powers.length - 1; i >= 0; i--)
        {
            dc.Power? power = HashlinkValues.ToObject<dc.Power>(powers.getDyn(i));
            var powerHasMatchingDestroyedAndOwnerMatchesHero = power is { destroyed: false } && ReferenceEquals(power.owner, hero);
            if (powerHasMatchingDestroyedAndOwnerMatchesHero)
            {
                power.destroy();
            }
        }
    }
}
