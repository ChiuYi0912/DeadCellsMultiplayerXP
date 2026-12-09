namespace DeadCellsMultiplayerX.Engine.Adapters.Loot;

using dc;
using dc.en;
using dc.en.inter;
using dc.en.loot;
using dc.h2d;
using dc.pr;
using dc.tool;
using dc.tool._Cooldown;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Engine.Adapters.Entities;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Engine.Serialization;
using HaxeProxy.Runtime;
using ModCore.Utilities;

internal static class NativeLoot
{
    // Cooldown used by Loot.lockFor and checked before the native magnet starts.
    private const int DropLockCooldown = 371195904;

    public static bool IsResource(Entity entity)
        => entity is GoldOre or Gem
            || (entity is GenericCell && entity.GetType() == typeof(GenericCell))
            || IsDoorKey(entity);

    public static bool IsDoorKey(Entity entity)
        => entity is PreciousItem key && key.item?.hasTag("Key".AsHaxeString()) == true;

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
            ItemDrop drop when !NativeItemDrop.IsSharedEquipment(drop) => new LootSpawnData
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
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        var item = GameDataSerializer.Deserialize<InventItem>(bytes);
        if (item is null)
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

    public static bool IsInPickupRange(Entity entity, Hero hero)
        => NativeDropRange.Contains(entity, hero, entity is Loot pickup ? pickup.pickDist : 2);

    public static bool IsInMagnetRange(Loot loot, Hero hero)
        => NativeDropRange.Contains(loot, hero, loot.magnetDist)
            && (!loot.needSightToMagnet
                || loot.sightCheckCase(hero.cx, hero.cy, Ref<bool>.In(true), null));

    public static bool IsDropLocked(Loot loot)
        => loot.cd.fastCheck.exists(DropLockCooldown);

    public static void ResetMagnet(Loot loot, double cellScale)
    {
        loot.loseMagnet();

        if (loot is GenericCell cell)
        {
            var sprite = cell.stuckToHead ? cell.cell : null;
            if (sprite != null)
            {
                sprite.setBlendMode(new BlendMode.Alpha());
                sprite.alpha = System.Math.Min(1, sprite.alpha * 2);
            }

            cell.stuckToHead = false;
            cell.scale = cellScale;
        }
    }

    public static void CopyDropMotion(Loot from, Loot to)
    {
        to.setPosCase(from.cx, from.cy, from.xr, from.yr);
        to.dir = from.dir;
        to.dx = from.dx;
        to.dy = from.dy;
        to.bdx = from.bdx;
        to.bdy = from.bdy;
        to.magnetDist = from.magnetDist;
        to.pickDist = from.pickDist;
        to.needSightToMagnet = from.needSightToMagnet;
        to.magnetMaxDurationS = from.magnetMaxDurationS;
        to.lifeTimer = from.lifeTimer;

        if (from.cd.fastCheck.get(DropLockCooldown) is CdInst { frames: > 0 } locked)
        {
            to.lockFor(locked.frames / from.cd.baseFps);
        }
    }

    public static GoldNugget? FindGoldNugget(Level level, int cx, int cy)
    {
        var entities = level.entities;
        for (var i = 0; i < entities.length; i++)
        {
            if (entities.getDyn(i) is GoldNugget { destroyed: false } nugget
                && nugget.cx == cx
                && nugget.cy == cy)
            {
                return nugget;
            }
        }

        return null;
    }

    public static void DisableEntityPickup(Entity entity)
    {
        if (entity is Loot pickup)
        {
            pickup.canBePickedByEntity = false;
        }
    }
}
