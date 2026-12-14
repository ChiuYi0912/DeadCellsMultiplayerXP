namespace DeadCellsMultiplayerX.Gameplay.Heroes;

using dc.en;
using DeadCellsMultiplayerX.Engine;

internal static class HeroPowers
{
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
