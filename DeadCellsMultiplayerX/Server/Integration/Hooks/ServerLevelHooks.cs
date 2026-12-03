namespace DeadCellsMultiplayerX.Server.Integration.Hooks;

using dc;
using dc.cine;
using dc.hl.types;
using dc.level;
using dc.pr;
using dc.tool;
using DeadCellsMultiplayerX.Engine.Adapters.Levels;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Engine.Utilities;
using HaxeProxy.Runtime;

internal sealed class ServerLevelHooks(IServerLevelHookHost host)
{
    private readonly IServerLevelHookHost host = host;

    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_LevelAreaAffect.init += this.Hook_LevelAreaAffect_init,
            () => Hook_LevelAreaAffect.init -= this.Hook_LevelAreaAffect_init
        );

        group.Subscribe(
            () => Hook_LevelTransition.loadNewLevel += this.Hook_LevelTransition_loadNewLevel,
            () => Hook_LevelTransition.loadNewLevel -= this.Hook_LevelTransition_loadNewLevel
        );
        group.Subscribe(
            () => Hook__LevelTransition.__constructor__ += Hook__LevelTransition___constructor__,
            () => Hook__LevelTransition.__constructor__ -= Hook__LevelTransition___constructor__
        );
    }

    private static void Hook__LevelTransition___constructor__(
        Hook__LevelTransition.orig___constructor__ orig, LevelTransition self, String mainId, LevelMap map,
        int? linkId, CPoint heroPosAfterBossRuneReload, Ref<bool> noLoadingData)
    {
        orig(self, mainId, map, linkId, heroPosAfterBossRuneReload, noLoadingData);
        LevelUtils.CaptureSubLevelIndices(Game.Class.ME);
    }

    private void Hook_LevelTransition_loadNewLevel(Hook_LevelTransition.orig_loadNewLevel orig, LevelTransition self)
    {
        this.host.OnLevelLoading(self);
        NativeLevelTransition.Load(self);
    }

    private void Hook_LevelAreaAffect_init(Hook_LevelAreaAffect.orig_init orig, LevelAreaAffect self, int x, int y, double durationS, int a, double aDurationS, double aValue, ArrayObj affixes)
    {
        orig(self, x, y, durationS, a, aDurationS, aValue, affixes);
        this.host.RegisterAreaAffect(self);
    }
}
