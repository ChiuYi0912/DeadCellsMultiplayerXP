namespace DeadCellsMultiplayerX.Engine.Adapters.Loot;

using dc;
using dc.en;
using dc.en.inter;
using dc.en.loot;
using dc.h2d;
using dc.level;
using dc.pr;
using dc.tool;
using dc.tool._Cooldown;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Engine.Adapters.Snapshots;
using Hashlink.Virtuals;
using HaxeProxy.Runtime;
using ModCore.Utilities;
using Serilog;

internal static class NativeLoot
{
    // Cooldown used by Loot.lockFor and checked before the native magnet starts.
    private const int DropLockCooldown = 371195904;
    private static readonly ILogger Logger = Log.ForContext(typeof(NativeLoot));

    public static bool IsEquipment(InventItem item)
        => item.kind is InventItemKind.Weapon or InventItemKind.Active;

    public static bool IsPlainRoomEquipment(Level level, ItemDrop drop)
    {
        if (!ReferenceEquals(drop._level, level) || drop is not
            {
                isNew: true, inArmory: false, allowSale: false, pickLocked: false,
                pickOnTouch: false, wasHidden: false, item: { } item,
            }
            || !IsEquipment(item) || string.IsNullOrEmpty(ItemCodec.GetItemId(item)))
        {
            return false;
        }

        var room = level.map?.getRoomAt(drop.cx, drop.cy);
        if (room?.loots is not { } placements || room.rType?.ToString() is "Entrance" or "MultiTreasure" or "ScoringTreasure")
        {
            return false;
        }

        // The room placement owns the original InventItem. A matching ID or tile alone cannot establish its source.
        for (var i = 0; i < placements.length; i++)
        {
            if (placements.getDyn(i) is RoomLoot.FreeItem { Param3: false, Param2: { } placedItem } placement
                && placedItem.HashlinkPointer == item.HashlinkPointer
                && !room.hasMarkerAt("FixedBlueprint".AsHaxeString(), placement.Param0, placement.Param1))
            {
                return true;
            }
        }
        return false;
    }

    public static bool IsSharedDelayedDrop(LootType? kind) => kind switch
    {
        LootType.MoneyGold or LootType.MoneyGem or LootType.MoneyGoldCombo or LootType.MoneyGemCombo
            or LootType.GenericCell or LootType.GenericCellBonus => true,
        LootType.InvItem { Param0: { } equipment } => IsEquipment(equipment),
        _ => false,
    };

    public static bool RemoveLocalDelayedDrops(Level level, int firstIndex)
    {
        var queue = level.newLoots;
        var removed = false;
        for (var i = queue.length - 1; i >= firstIndex; i--)
        {
            var drop = AffectCodec.ToVirtual<virtual_cx_cy_k_t_<double?>>(queue.array[i]);
            if (drop != null && IsSharedDelayedDrop(drop.k))
            {
                _ = queue.splice(i, 1);
                removed = true;
            }
        }
        return removed;
    }

    public static LootSpawnData? Describe(Entity entity)
    {
        var data = entity switch
        {
            GoldOre gold => new LootSpawnData { Kind = LootKind.Gold, Amount = gold.value, Combo = gold.fromCombo },
            Gem gem => new LootSpawnData { Kind = LootKind.Gem, Amount = gem.value, Combo = gem.fromCombo },
            GenericCell cell when cell.GetType() == typeof(GenericCell)
                => new LootSpawnData
                {
                    Kind = LootKind.Cell,
                    Amount = cell.value,
                    CellColor = cell.colorOverride,
                    CellScale = cell.scale,
                    CellHasLight = cell.hasLight,
                    CellDisableStats = cell.disableStats,
                },
            ItemDrop { inArmory: false, item: { } item } when IsEquipment(item)
                => new LootSpawnData { Kind = LootKind.Equipment, Item = ItemCodec.Collect(item) },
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
        var entity = data.Kind switch
        {
            LootKind.Gold when data.Amount > 0 => new GoldOre(level, data.Cx, data.Cy, data.Amount, Ref<bool>.In(data.Combo)),
            LootKind.Gem when data.Amount > 0 => new Gem(level, data.Cx, data.Cy, data.Amount, Ref<bool>.In(data.Combo)),
            LootKind.Cell when data.Amount > 0 => new GenericCell(
                level, data.Cx, data.Cy, Ref<bool>.In(data.CellHasLight), Ref<double>.In(data.CellScale), data.CellColor)
            { value = data.Amount, disableStats = data.CellDisableStats },
            LootKind.Equipment when data.Item is { } item
                && item.Kind is (int)InventItemKind.Indexes.Weapon or (int)InventItemKind.Indexes.Active
                => new ItemDrop(level, data.Cx, data.Cy, ItemCodec.Create(item), true, Ref<bool>.In(false)),
            _ => (Entity?)null,
        };
        if (entity == null)
        {
            return null;
        }

        entity.init();

        return entity;
    }

    public static bool IsInPickupRange(Entity entity, Hero hero)
        => IsInRange(entity, hero, entity is Loot pickup ? pickup.pickDist : 2);

    public static bool IsInMagnetRange(Loot loot, Hero hero)
        => IsInRange(loot, hero, loot.magnetDist)
            && (!loot.needSightToMagnet || loot.sightCheckCase(hero.cx, hero.cy, Ref<bool>.In(true), null));

    public static bool IsDropLocked(Loot loot) => loot.cd.fastCheck.exists(DropLockCooldown);

    public static void ResetMagnet(Loot loot, double cellScale)
    {
        loot.loseMagnet();
        if (loot is GenericCell cell)
        {
            if (cell.stuckToHead && cell.cell is { } sprite)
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

    private static bool IsInRange(Entity entity, Hero hero, double reach)
    {
        if (entity.destroyed || hero.destroyed || hero.life <= 0 || !ReferenceEquals(entity._level, hero._level))
        {
            return false;
        }
        var dx = entity.cx + entity.xr - hero.cx - hero.xr;
        var dy = entity.cy + entity.yr - hero.cy - hero.yr - ((entity.hei - hero.hei) / 48.0);
        return (dx * dx) + (dy * dy) <= reach * reach;
    }

    public static GoldNugget? FindGoldNugget(Level level, int cx, int cy)
    {
        var entities = level.entities;
        for (var i = 0; i < entities.length; i++)
        {
            if (entities.getDyn(i) is GoldNugget { destroyed: false } nugget
                && nugget.cx == cx && nugget.cy == cy)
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
