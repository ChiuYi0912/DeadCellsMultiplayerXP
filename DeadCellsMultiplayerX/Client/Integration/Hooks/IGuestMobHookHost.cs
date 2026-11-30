namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

using dc.en;
using DeadCellsMultiplayerX.Client.World.Mobs.Behavior;

/// <summary>该组 Hook 使用的宿主状态与操作。</summary>
internal interface IGuestMobHookHost
{
    ClientMobModifierRegistry? MobModifiers { get; }
    bool IsDeathSuppressed(Mob mob);
    long SyncedTimeMs { get; }
}
