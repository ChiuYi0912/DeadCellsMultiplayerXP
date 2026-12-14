namespace DeadCellsMultiplayerX.Gameplay.Loot;

using dc;
using dc.en;

internal static class PickupRange
{
    public static bool Contains(Entity entity, Hero hero, double reach)
    {
        var cannotReachPickup = entity.destroyed || hero.destroyed || hero.life <= 0 || !ReferenceEquals(entity._level, hero._level);
        if (cannotReachPickup)
        {
            return false;
        }
        var dx = entity.cx + entity.xr - hero.cx - hero.xr;
        var dy = entity.cy + entity.yr - hero.cy - hero.yr - ((entity.hei - hero.hei) / 48.0);
        return (dx * dx) + (dy * dy) <= reach * reach;
    }
}
