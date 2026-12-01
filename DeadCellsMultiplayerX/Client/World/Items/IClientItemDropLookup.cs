namespace DeadCellsMultiplayerX.Client.World.Items;

using System.Diagnostics.CodeAnalysis;
using dc.en.inter;

internal interface IClientItemDropLookup
{
    public bool TryGetDrop(uint netId, [NotNullWhen(true)] out ItemDrop? drop);

    public bool TryGetNetId(ItemDrop drop, out uint netId);
}
