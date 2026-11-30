namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

/// <summary>该组 Hook 使用的宿主状态与操作。</summary>
internal interface IGuestCombatHookHost
{
    bool IsApplyingServerAreaAffect { get; }
}
