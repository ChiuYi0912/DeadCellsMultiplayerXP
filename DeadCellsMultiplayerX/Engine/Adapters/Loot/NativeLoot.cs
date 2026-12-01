namespace DeadCellsMultiplayerX.Engine.Adapters.Loot;

using dc;
using dc.en;
using dc.en.inter;
using dc.en.loot;
using dc.h2d;
using dc.pr;
using dc.tool._Cooldown;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Engine.Adapters.Entities;
using HaxeProxy.Runtime;

internal static class NativeLoot
{
    // Cooldown used by Loot.lockFor and checked before the native magnet starts.
    private const int DropLockCooldown = 371195904;

    public static bool IsResource(Entity entity)
        => entity is GoldOre or Gem || (entity is GenericCell && entity.GetType() == typeof(GenericCell));

    public static bool IsSharedDelayedDrop(LootType? kind)
        => kind is LootType.MoneyGold or LootType.MoneyGem or LootType.MoneyGoldCombo or LootType.MoneyGemCombo
            or LootType.GenericCell or LootType.GenericCellBonus;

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
        => NativeDropRange.Contains(entity, hero, entity is Loot pickup ? pickup.pickDist : 2);

    public static bool IsInMagnetRange(Loot loot, Hero hero)
        => NativeDropRange.Contains(loot, hero, loot.magnetDist)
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
