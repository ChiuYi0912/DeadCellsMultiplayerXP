namespace DeadCellsMultiplayerX.Engine.Adapters.Items;

using dc;
using dc.en;
using dc.en.inter;
using dc.pr;
using dc.tool;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Engine.Adapters.Entities;
using HaxeProxy.Runtime;
using ModCore.Utilities;

internal static class NativeItemDrop
{
    internal static bool IsEquipment(InventItem item)
        => (item.kind is InventItemKind.Weapon or InventItemKind.Active)
            && !string.IsNullOrEmpty(ItemCodec.GetItemId(item));

    public static bool IsSharedEquipment(ItemDrop drop)
    {
        if (drop == null || drop.inArmory)
        {
            return false;
        }

        var item = drop.item;
        return item != null && IsEquipment(item);
    }

    public static bool IsDelayedEquipment(LootType? kind)
    {
        var item = (kind as LootType.InvItem)?.Param0;
        return item != null && IsEquipment(item);
    }

    public static bool IsPairedWeapon(InventItem item)
        => item.get_pairedItem() != null
            || item.hasTag("DualWeaponBase".AsHaxeString())
            || item.hasTag("DualWeaponOffhand".AsHaxeString());

    public static InventItem? FindRequiredReplacement(Inventory inventory, InventItem item)
    {
        if (item.authorizeDoublons())
        {
            return null;
        }
        var id = item.kind switch
        {
            InventItemKind.Weapon weapon => weapon.Param0,
            InventItemKind.Active active => active.Param0,
            _ => null,
        };
        return id == null ? null : inventory.findItemKindOrTransformed(id, true);
    }

    public static ItemDropSpawnData Describe(ItemDrop drop)
        => new() { Cx = drop.cx, Cy = drop.cy, Item = ItemCodec.Collect(drop.item), LongPressPickup = drop.longPressPickup };

    public static ItemDrop? Create(Level level, ItemDropSpawnData data)
    {
        var item = data.Item;
        if (item == null || string.IsNullOrEmpty(item.ItemId)
            || item.Kind is not ((int)InventItemKind.Indexes.Weapon or (int)InventItemKind.Indexes.Active))
        {
            return null;
        }

        var drop = new ItemDrop(level, data.Cx, data.Cy, ItemCodec.Create(item), true, Ref<bool>.In(false))
        {
            pickOnTouch = false,
        };
        var longPressPickup = data.LongPressPickup;
        if (longPressPickup.HasValue)
        {
            drop.longPressPickup = longPressPickup.Value;
        }
        drop.init();
        return drop;
    }

    public static bool IsInPickupRange(ItemDrop drop, Hero hero) => NativeDropRange.Contains(drop, hero, 2);
}
