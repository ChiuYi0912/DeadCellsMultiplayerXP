namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using dc.en;
using dc.hl.types;
using dc.tool.weap;
using dc.tool;
using dc;

internal sealed class GuestCombatHookAdapter(IGuestCombatHookHost host)
{
    private readonly IGuestCombatHookHost host = host;

    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_Power.update += Hook_Power_update,
            () => Hook_Power.update -= Hook_Power_update);

        group.Subscribe(
            () => Hook_LevelAreaAffect.init += this.Hook_LevelAreaAffect_init,
            () => Hook_LevelAreaAffect.init -= this.Hook_LevelAreaAffect_init);

        group.Subscribe(
            () => Hook_LevelAreaAffect.applyAnotherAffect += this.Hook_LevelAreaAffect_applyAnotherAffect,
            () => Hook_LevelAreaAffect.applyAnotherAffect -= this.Hook_LevelAreaAffect_applyAnotherAffect);

        group.Subscribe(
            () => Hook_BaseShield.counterGrenade += Hook_BaseShield_counterGrenade,
            () => Hook_BaseShield.counterGrenade -= Hook_BaseShield_counterGrenade);
    }
    private static void Hook_BaseShield_counterGrenade(
        Hook_BaseShield.orig_counterGrenade orig,
        BaseShield self,
        Grenade source) => ShieldGrenadeCounter.Run(self, () => orig(self, source));

    /// <summary>
    /// 只允许服务端快照应用 LevelAreaAffect。
    /// </summary>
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
        if (!this.host.IsApplyingServerAreaAffect)
        {
            return;
        }

        orig(self, x, y, durationS, a, aDurationS, aValue, affixes);
    }

    /// <summary>
    /// 只允许服务端快照应用。
    /// </summary>
    private void Hook_LevelAreaAffect_applyAnotherAffect(
        Hook_LevelAreaAffect.orig_applyAnotherAffect orig,
        LevelAreaAffect self,
        double a,
        int aDurationS,
        double aValue,
        double affixes,
        ArrayObj prev)
    {
        if (!this.host.IsApplyingServerAreaAffect)
        {
            return;
        }

        orig(self, a, aDurationS, aValue, affixes, prev);
    }

    private static void Hook_Power_update(Hook_Power.orig_update orig, Power self)
    {
        if (self == null)
        {
            return;
        }

        var owner = self.owner;
        if (owner == null || owner._level == null)
        {
            try
            {
                self.destroy();
            }
            catch
            {
                // 无法安全销毁时跳过 update
            }

            return;
        }

        orig(self);
    }
}
