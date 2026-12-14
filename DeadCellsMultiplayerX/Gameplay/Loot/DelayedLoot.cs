namespace DeadCellsMultiplayerX.Gameplay.Loot;

using dc.hl.types;
using dc.pr;
using DeadCellsMultiplayerX.Engine;
using Hashlink.Virtuals;

internal static class DelayedLoot
{
    public static void RemoveFrom(Level? level, int firstIndex)
    {
        var queue = level?.newLoots;
        if (queue != null)
        {
            var firstIndexIsInBounds = firstIndex < queue.length;
            if (firstIndexIsInBounds)
            {
                queue.resize(firstIndex);
            }
        }
    }

    public static void SpawnFrom(Level? level, int firstIndex)
    {
        if (level is null)
        {
            return;
        }

        var queue = level.newLoots;
        if (queue == null)
        {
            return;
        }

        var firstIndexAtLeastLength = firstIndex >= queue.length;
        if (firstIndexAtLeastLength)
        {
            return;
        }

        var drops = (ArrayObj)queue.splice(firstIndex, queue.length - firstIndex);
        try
        {
            for (var i = 0; i < drops.length; i++)
            {
                var drop = HashlinkValues.ToVirtual<virtual_cx_cy_k_t_<double>>(drops.array[i]);
                drop?.t = 0;
            }

            level.newLoots = drops;
            // Some native loot kinds return after spawning a single entry.
            while (drops.length > 0)
            {
                var remaining = drops.length;
                level.updatedDelayedLoots();
                var lengthAtLeastRemaining = drops.length >= remaining;
                if (lengthAtLeastRemaining)
                {
                    break;
                }
            }
        }
        finally
        {
            level.newLoots = queue;
            for (var i = 0; i < drops.length; i++)
            {
                queue.push(drops.getDyn(i));
            }
        }
    }
}
