namespace DeadCellsMultiplayerX.Gameplay.Levels;

using dc;
using dc.hl.types;
using dc.pr;

internal static class LevelEntities
{
    public static IEnumerable<T> Active<T>(this Level level) where T : Entity
        => Live<T>(level.entities);

    // Saved entities can also be present in either live collection. Keep save order during reload.
    public static IEnumerable<T> IncludingSaved<T>(this Level level) where T : Entity
        => Live<T>(level.savedEntities)
            .Concat(Live<T>(level.entities))
            .Concat(Live<T>(level.qTreeEntities))
            .DistinctBy(static entity => entity.HashlinkPointer);

    private static IEnumerable<T> Live<T>(ArrayObj? entities) where T : Entity
    {
        if (entities == null)
        {
            yield break;
        }
        for (var i = 0; i < entities.length; i++)
        {
            if (entities.getDyn(i) is T { destroyed: false } entity)
            {
                yield return entity;
            }
        }
    }
}
