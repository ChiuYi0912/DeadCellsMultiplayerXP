namespace DeadCellsMultiplayerX.Engine.Adapters.Heroes;

using dc.en;
using dc.tool;
using DeadCellsMultiplayerX.Engine.Adapters.Snapshots;
using HaxeProxy.Runtime;
using ModCore.Utilities;

/// <summary>保留现有近战补命中规则；不负责武器释放、装备或动作调度。</summary>
internal static class WeaponHitFallback
{
    public static List<(Mob Mob, int Life)> Capture(Weapon weapon, Hero hero)
    {
        var candidates = new List<(Mob, int)>();
        if (weapon.isBow() || weapon.item?.hasTag("Ranged".AsHaxeString()) == true || hero._level == null)
        {
            return candidates;
        }

        var seen = new HashSet<Mob>();
        var level = hero._level;
        var mobs = level.teamMob?.asMobs;
        var props = level.teamProp?.asMobs;
        var entities = level.entities;
        for (var i = 0; i < (mobs?.length ?? 0); i++)
        {
            Add(AffectCodec.ToObject<Mob>(mobs!.getDyn(i)));
        }
        for (var i = 0; i < (props?.length ?? 0); i++)
        {
            Add(AffectCodec.ToObject<Mob>(props!.getDyn(i)));
        }
        for (var i = 0; i < (entities?.length ?? 0); i++)
        {
            Add(AffectCodec.ToObject<Mob>(entities!.getDyn(i)));
        }

        return candidates;

        void Add(Mob? mob)
        {
            if (mob != null && !mob.destroyed && mob.life > 0 && seen.Add(mob)
                && !ReferenceEquals(mob._team, hero._team) && weapon.canHit(mob, null))
            {
                candidates.Add((mob, mob.life));
            }
        }
    }

    public static void HitEligibleMobs(Weapon weapon, List<(Mob Mob, int Life)> candidates)
    {
        if (weapon.destroyed)
        {
            return;
        }

        foreach (var (mob, life) in candidates)
        {
            if (!mob.destroyed && mob.life == life && weapon.canHit(mob, null))
            {
                weapon.hitFromWeapon(mob, Ref<int>.In(-1));
            }
        }
    }
}
