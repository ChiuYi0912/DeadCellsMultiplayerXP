namespace DeadCellsMultiplayerX.Server.Integration.Hooks;

using dc.cine;
using dc.tool;

/// <summary>该组 Hook 使用的宿主状态与操作。</summary>
internal interface IServerLevelHookHost
{
    void OnLevelLoading(LevelTransition transition);
    void RegisterAreaAffect(LevelAreaAffect areaAffect);
}
