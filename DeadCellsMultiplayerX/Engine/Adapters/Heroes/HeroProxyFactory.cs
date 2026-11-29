namespace DeadCellsMultiplayerX.Engine.Adapters.Heroes;

using dc.en;
using dc.en.hero;
using DeadCellsMultiplayerX.Engine.Adapters.Snapshots;


internal static class HeroProxyFactory
{

    /// <summary>Server proxy disposal: uses set_level(null).</summary>
    public static void DisposeServer(Beheaded hero)
    {
        if (hero == null)
        {
            return;
        }

        DestroyPowers(hero);
        if (hero._team != null)
        {
            if (hero._targetable)
            {
                _ = hero.set_targetable(false);
            }

            hero._team.removeMember(hero);
        }

        if (!hero.destroyed)
        {
            if (hero._level != null)
            {
                hero.destroy();
            }
            hero.dispose();
        }
        if (hero._level != null)
        {
            _ = hero.set_level(null);
        }

        hero._team = null;
    }

    public static void DestroyPowers(Hero hero)
    {
        var powers = hero._level?.powers;
        if (powers == null)
        {
            return;
        }
        for (var i = powers.length - 1; i >= 0; i--)
        {
            dc.Power? power = AffectCodec.ToObject<dc.Power>(powers.getDyn(i));
            if (power is { destroyed: false } && ReferenceEquals(power.owner, hero))
            {
                power.destroy();
            }
        }
    }

    public static void DisposeClient(Beheaded hero)
    {
        if (hero == null)
        {
            return;
        }
        DestroyPowers(hero);

        if (hero._level != null && !hero.destroyed)
        {
            hero.destroy();

        }
    }
}
