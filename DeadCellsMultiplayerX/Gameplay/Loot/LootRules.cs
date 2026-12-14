namespace DeadCellsMultiplayerX.Gameplay.Loot;

using dc;
using dc.en;
using dc.en.inter;
using dc.en.loot;
using dc.h2d;
using dc.pr;
using dc.tool._Cooldown;
using DeadCellsMultiplayerX.Gameplay.Levels;
using HaxeProxy.Runtime;
using ModCore.Utilities;

internal static class LootRules
{
    // Cooldown used by Loot.lockFor and checked before the native magnet starts.
    private const int DropLockCooldown = 371195904;

    public static bool IsResource(Entity entity)
        => entity is GoldOre or Gem
            || (entity is GenericCell && entity.GetType() == typeof(GenericCell))
            || IsDoorKey(entity);

    public static bool IsDoorKey(Entity entity)
        => entity is PreciousItem key && key.item?.hasTag("Key".AsHaxeString()) == true;

    public static bool IsInPickupRange(Entity entity, Hero hero)
        => PickupRange.Contains(entity, hero, entity is Loot pickup ? pickup.pickDist : 2);

    public static bool IsInMagnetRange(Loot loot, Hero hero)
        => PickupRange.Contains(loot, hero, loot.magnetDist)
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
        => level.Active<GoldNugget>().FirstOrDefault(nugget => nugget.cx == cx && nugget.cy == cy);

    public static void DisableEntityPickup(Entity entity)
    {
        if (entity is Loot pickup)
        {
            pickup.canBePickedByEntity = false;
        }
    }
}
