namespace DeadCellsMultiplayerX.Engine.Adapters.Entities;

using dc;
using dc.hl.types;
using dc.pr;
using DeadCellsMultiplayerX.Engine.Adapters.Snapshots;
using Hashlink.Virtuals;

internal static class NativeDropQueue
{
    public static void RemoveMatching(Level? level, int firstIndex, Predicate<LootType?> matches)
    {
        if (level?.newLoots is not { } queue)
        {
            return;
        }

        for (var i = queue.length - 1; i >= firstIndex; i--)
        {
            if (matches(ReadKind(queue, i)))
            {
                queue.splice(i, 1);
            }
        }
    }

    private static LootType? ReadKind(ArrayObj queue, int index)
        => AffectCodec.ToVirtual<virtual_cx_cy_k_t_<double?>>(queue.array[index])?.k;
}
