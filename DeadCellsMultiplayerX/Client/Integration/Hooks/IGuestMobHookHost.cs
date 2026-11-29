namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

using dc.en;
using DeadCellsMultiplayerX.Client.Presentation.Combat;
using DeadCellsMultiplayerX.Client.World.Mobs.Behavior;

/// <summary>该组 Hook 使用的宿主状态与操作。</summary>
internal interface IGuestMobHookHost
{
    ClientMobModifierRegistry? MobModifiers { get; }
    bool IsRemoteMob(Mob mob);
    bool IsDeathSuppressed(Mob mob);
    long SyncedTimeMs { get; }
    GuestCombatPresentation Combat { get; }
}
