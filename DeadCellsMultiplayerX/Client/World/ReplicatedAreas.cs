namespace DeadCellsMultiplayerX.Client.World;

using dc.hl.types;
using dc.tool;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Engine;

internal sealed class ReplicatedAreas(GuestGameSession session)
{
    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_LevelAreaAffect.init += this.InitializeArea,
            () => Hook_LevelAreaAffect.init -= this.InitializeArea);

        group.Subscribe(
            () => Hook_LevelAreaAffect.applyAnotherAffect += this.AddAffect,
            () => Hook_LevelAreaAffect.applyAnotherAffect -= this.AddAffect);
    }

    /// <summary>
    /// 只允许服务端快照应用 LevelAreaAffect
    /// </summary>
    private void InitializeArea(Hook_LevelAreaAffect.orig_init orig, LevelAreaAffect self, int x, int y, double durationS, int a, double aDurationS, double aValue, ArrayObj affixes)
    {
        var clientWorldIsApplyingServerAreaAffectIsFalse = session.ClientWorld?.IsApplyingServerAreaAffect != true;
        if (clientWorldIsApplyingServerAreaAffectIsFalse)
        {
            return;
        }

        orig(self, x, y, durationS, a, aDurationS, aValue, affixes);
    }

    private void AddAffect(Hook_LevelAreaAffect.orig_applyAnotherAffect orig, LevelAreaAffect self, double a, int aDurationS, double aValue, double affixes, ArrayObj prev)
    {
        var isLocalAreaEffect = session.ClientWorld?.IsApplyingServerAreaAffect != true;
        if (isLocalAreaEffect)
        {
            return;
        }

        orig(self, a, aDurationS, aValue, affixes, prev);
    }

    //暂时修复
}
