namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Items;

using System.Diagnostics.CodeAnalysis;
using dc.en.inter;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Entities;
using DeadCellsMultiplayerX.Contracts.Entities;

internal sealed class ClientItemDropLookup(ClientEntityStore store) : IClientItemDropLookup
{
    public bool TryGetDrop(uint netId, [NotNullWhen(true)] out ItemDrop? drop)
    {
        if (store.GetRecord(netId) is { Kind: EntityKind.ItemDrop } record
            && store.GetByPointer(record.NativePointer) is ItemDrop { destroyed: false } itemDrop)
        {
            drop = itemDrop;
            return true;
        }
        drop = null;
        return false;
    }

    public bool TryGetNetId(ItemDrop drop, out uint netId)
    {
        var isRegisteredItemDrop = store.TryGetNetId(drop, out netId) && store.GetRecord(netId)?.Kind == EntityKind.ItemDrop && !drop.destroyed;
        if (isRegisteredItemDrop)
        {
            return true;
        }
        netId = 0;
        return false;
    }
}
