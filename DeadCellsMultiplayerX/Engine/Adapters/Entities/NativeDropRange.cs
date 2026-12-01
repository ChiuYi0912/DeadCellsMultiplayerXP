namespace DeadCellsMultiplayerX.Engine.Adapters.Entities;

using dc;
using dc.en;

internal static class NativeDropRange
{
    public static bool Contains(Entity entity, Hero hero, double reach)
    {
        if (entity.destroyed || hero.destroyed || hero.life <= 0 || !ReferenceEquals(entity._level, hero._level))
        {
            return false;
        }
        var dx = entity.cx + entity.xr - hero.cx - hero.xr;
        var dy = entity.cy + entity.yr - hero.cy - hero.yr - ((entity.hei - hero.hei) / 48.0);
        return (dx * dx) + (dy * dy) <= reach * reach;
    }
}
