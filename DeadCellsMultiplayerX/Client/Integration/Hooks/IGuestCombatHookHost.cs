namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

using dc.en;
using DeadCellsMultiplayerX.Client.Presentation.Combat;

/// <summary>该组 Hook 使用的宿主状态与操作。</summary>
internal interface IGuestCombatHookHost
{
    bool IsRemoteMob(Mob mob);
    bool IsApplyingServerAreaAffect { get; }
    GuestCombatPresentation Combat { get; }
}
