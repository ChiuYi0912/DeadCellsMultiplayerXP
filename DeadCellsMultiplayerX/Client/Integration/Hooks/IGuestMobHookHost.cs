namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

using dc.en;
using DeadCellsMultiplayerX.Client.World.Mobs.Behavior;

internal interface IGuestMobHookHost
{
    ClientMobModifierRegistry? MobModifiers { get; }
    bool IsDeathSuppressed(Mob mob);
    bool IsReplicatedMob(Mob mob);
    long SyncedTimeMs { get; }
}
