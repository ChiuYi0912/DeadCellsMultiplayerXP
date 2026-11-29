namespace DeadCellsMultiplayerX.Server.Integration.Hooks;

using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using dc.cine;
using dc.hl.types;
using dc.tool;
using DeadCellsMultiplayerX.Engine.Adapters.Levels;

/// <summary>
/// 转交主关卡加载完成通知，并登记服务端运行时创建的动态区域。
/// </summary>
internal sealed class ServerLevelHooks(IServerLevelHookHost host)
{
    private readonly IServerLevelHookHost host = host;

    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_LevelAreaAffect.init += this.Hook_LevelAreaAffect_init,
            () => Hook_LevelAreaAffect.init -= this.Hook_LevelAreaAffect_init);

        group.Subscribe(() => Hook_LevelTransition.loadNewLevel += this.Hook_LevelTransition_loadNewLevel,
            () => Hook_LevelTransition.loadNewLevel -= this.Hook_LevelTransition_loadNewLevel);
    }
    private void Hook_LevelTransition_loadNewLevel(Hook_LevelTransition.orig_loadNewLevel orig, LevelTransition self)
    {
        this.host.OnLevelLoading(self);
        NativeLevelTransition.Load(self);
    }

    private void Hook_LevelAreaAffect_init(
        Hook_LevelAreaAffect.orig_init orig,
        LevelAreaAffect self,
        int x,
        int y,
        double durationS,
        int a,
        double aDurationS,
        double aValue,
        ArrayObj affixes)
    {
        orig(self, x, y, durationS, a, aDurationS, aValue, affixes);
        this.host.RegisterAreaAffect(self);
    }
}
