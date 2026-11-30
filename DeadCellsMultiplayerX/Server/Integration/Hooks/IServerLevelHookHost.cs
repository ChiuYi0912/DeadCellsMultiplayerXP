namespace DeadCellsMultiplayerX.Server.Integration.Hooks;

using dc.cine;
using dc.tool;

internal interface IServerLevelHookHost
{
    void OnLevelLoading(LevelTransition transition);
    void RegisterAreaAffect(LevelAreaAffect areaAffect);
}
