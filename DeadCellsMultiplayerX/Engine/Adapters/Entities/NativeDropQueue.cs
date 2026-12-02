namespace DeadCellsMultiplayerX.Engine.Adapters.Entities;

using dc.hl.types;
using dc.pr;
using DeadCellsMultiplayerX.Engine.Adapters.Snapshots;
using Hashlink.Virtuals;

internal static class NativeDropQueue
{
    public static void RemoveFrom(Level? level, int firstIndex)
    {
        var queue = level?.newLoots;
        if (queue != null && firstIndex < queue.length)
        {
            queue.resize(firstIndex);
        }
    }

    public static void SpawnFrom(Level? level, int firstIndex)
    {
        if (level is null)
        {
            return;
        }

        var queue = level.newLoots;
        if (queue == null || firstIndex >= queue.length)
        {
            return;
        }

        var drops = (ArrayObj)queue.splice(firstIndex, queue.length - firstIndex);
        try
        {
            for (var i = 0; i < drops.length; i++)
            {
                var drop = AffectCodec.ToVirtual<virtual_cx_cy_k_t_<double>>(drops.array[i]);
                drop?.t = 0;
            }

            level.newLoots = drops;
            // Some native loot kinds return after spawning a single entry.
            while (drops.length > 0)
            {
                var remaining = drops.length;
                level.updatedDelayedLoots();
                if (drops.length >= remaining)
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
