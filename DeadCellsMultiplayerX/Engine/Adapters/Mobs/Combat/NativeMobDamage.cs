namespace DeadCellsMultiplayerX.Engine.Adapters.Mobs.Combat;

using dc;
using dc.en;
using dc.en.mob;
using dc.tool.atk;

internal static class NativeMobDamage
{
    private const int OneDamagePerHitAffect = 26;

    public static bool IsDirectHeroAttack(Mob mob, AttackData attack)
        => IsSupportedTarget(mob) && attack.source is Hero && attack.carrier is null or Hero
            && attack.dmgType is DamageType.Physical or DamageType.PhysicalAffect;

    public static bool IsSupportedTarget(Mob mob) => mob is not Boss;

    public static bool HasUncappedHitDamage(Mob mob)
        => !(mob.dmgSoftCapMin >= 0 && mob.dmgSoftCapMax >= 0) && !mob.hasAffect(OneDamagePerHitAffect);

    public static int GetLethalDamage(int lifeLost, int finalDamage, int inflictedDamage) =>
        inflictedDamage >= lifeLost
            ? System.Math.Max(lifeLost, finalDamage - (inflictedDamage - lifeLost))
            : lifeLost;
}
