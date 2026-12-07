namespace DeadCellsMultiplayerX.Server.World.Mobs.Combat;

using dc;
using dc.en;
using DeadCellsMultiplayerX.Server.World.Heroes;

internal interface IServerMobThreat
{
    event Action<Mob, Hero?>? SelectingTarget;
    event Action<Mob>? ThreatUpdated;

    void MeasureMobDamage(Mob mob, Entity? source, Action apply);
    bool IsValidTarget(Mob mob, ServerHero hero);
    bool TryGetTargetHero(Mob mob, Entity? entity, out ServerHero hero);
    ServerHero? ResolveBossTarget(Mob mob);
    void ForgetMob(Mob mob);
}
