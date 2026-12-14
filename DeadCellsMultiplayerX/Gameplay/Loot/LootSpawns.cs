namespace DeadCellsMultiplayerX.Gameplay.Loot;

using dc;
using dc.en.inter;
using dc.en.loot;
using dc.pr;
using dc.tool;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Gameplay.Items;
using DeadCellsMultiplayerX.Gameplay.Serialization;
using HaxeProxy.Runtime;
using ModCore.Utilities;

internal static class LootSpawns
{
    public static LootSpawnData? Describe(Entity entity)
    {
        var data = entity switch
        {
            GoldOre gold => new LootSpawnData
            {
                Kind = LootKind.Gold,
                Amount = gold.value,
                Combo = gold.fromCombo,
            },
            Gem gem => new LootSpawnData
            {
                Kind = LootKind.Gem,
                Amount = gem.value,
                Combo = gem.fromCombo,
            },
            GenericCell cell when cell.GetType() == typeof(GenericCell) => new LootSpawnData
            {
                Kind = LootKind.Cell,
                Amount = cell.value,
                CellColor = cell.colorOverride,
                CellScale = cell.scale,
                CellHasLight = cell.hasLight,
                CellDisableStats = cell.disableStats,
            },
            BrBlueprint blueprint => new LootSpawnData
            {
                Kind = LootKind.BossRushBlueprint,
                ItemId = blueprint.itemId.ToString(),
                BlueprintPartRarity = blueprint.partRarity,
                FlawlessBlueprint = blueprint.flawless,
            },
            Blueprint blueprint => new LootSpawnData
            {
                Kind = LootKind.Blueprint,
                ItemId = blueprint.itemId.ToString(),
            },
            Ammo ammo => new LootSpawnData
            {
                Kind = LootKind.Ammo,
                NativeItem = GameDataSerializer.Serialize(ammo.item),
            },
            HealDrop heal => new LootSpawnData
            {
                Kind = LootKind.Heal,
                HealPercent = heal.healPct,
            },
            Heart heart => new LootSpawnData
            {
                Kind = LootKind.Heart,
                BigHeart = heart.big,
            },
            BossCell cell => new LootSpawnData
            {
                Kind = LootKind.BossCell,
                ItemId = ItemCodec.GetItemId(cell.item),
            },
            PreciousItem item => new LootSpawnData
            {
                Kind = LootKind.PreciousItem,
                NativeItem = GameDataSerializer.Serialize(item.item),
            },
            ComboMultDrop combo => new LootSpawnData
            {
                Kind = LootKind.ComboMultiplier,
                ComboColor = combo.col,
            },
            ItemDrop drop when !EquipmentDrops.IsSharedEquipment(drop) => new LootSpawnData
            {
                Kind = LootKind.ItemDrop,
                NativeItem = GameDataSerializer.Serialize(drop.item),
                PickOnTouch = drop.pickOnTouch,
                LongPressPickup = drop.longPressPickup,
            },
            _ => null,
        };

        if (data != null)
        {
            data.Cx = entity.cx;
            data.Cy = entity.cy;
        }

        return data;
    }

    public static Entity? Create(Level level, LootSpawnData data)
    {
        var x = data.Cx;
        var y = data.Cy;
        var id = string.IsNullOrEmpty(data.ItemId) ? null : data.ItemId;

        var entity = data.Kind switch
        {
            LootKind.Gold when data.Amount > 0 =>
                new GoldOre(level, x, y, data.Amount, Ref<bool>.In(data.Combo)),
            LootKind.Gem when data.Amount > 0 =>
                new Gem(level, x, y, data.Amount, Ref<bool>.In(data.Combo)),
            LootKind.Cell when data.Amount > 0 => new GenericCell(
                level,
                x,
                y,
                Ref<bool>.In(data.CellHasLight),
                Ref<double>.In(data.CellScale),
                data.CellColor)
            {
                value = data.Amount,
                disableStats = data.CellDisableStats,
            },
            LootKind.Blueprint when id is not null => new Blueprint(level, x, y, id.AsHaxeString()),
            LootKind.BossRushBlueprint when id is not null =>
                new BrBlueprint(level, x, y, id.AsHaxeString(), data.BlueprintPartRarity, Ref<bool>.In(data.FlawlessBlueprint)),
            LootKind.BossCell when id is not null => new BossCell(level, x, y, id.AsHaxeString()),
            LootKind.Heal => new HealDrop(level, x, y, data.HealPercent),
            LootKind.Heart => new Heart(level, x, y, Ref<bool>.In(data.BigHeart)),
            LootKind.ComboMultiplier => new ComboMultDrop(level, x, y) { col = data.ComboColor },
            LootKind.Ammo or LootKind.PreciousItem or LootKind.ItemDrop => CreateDropFromNativeItem(level, data),
            _ => null,
        };

        if (entity == null)
        {
            return null;
        }

        entity.init();

        return entity;
    }

    private static Entity? CreateDropFromNativeItem(Level level, LootSpawnData data)
    {
        var bytes = data.NativeItem;
        if (bytes is null)
        {
            return null;
        }

        var bytesIsEmpty = bytes.Length == 0;
        if (bytesIsEmpty)
        {
            return null;
        }

        var item = GameDataSerializer.Deserialize<InventItem>(bytes);
        var itemIsMissing = item is null;
        if (itemIsMissing)
        {
            return null;
        }

        return data.Kind switch
        {
            LootKind.Ammo => new Ammo(level, data.Cx, data.Cy, item, level.game?.hero?._team),
            LootKind.PreciousItem => new PreciousItem(level, data.Cx, data.Cy, item),
            LootKind.ItemDrop => new ItemDrop(level, data.Cx, data.Cy, item, true, Ref<bool>.In(false))
            {
                pickOnTouch = data.PickOnTouch,
                longPressPickup = data.LongPressPickup,
            },
            _ => null,
        };
    }
}
