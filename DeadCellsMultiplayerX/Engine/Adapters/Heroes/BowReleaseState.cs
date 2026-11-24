namespace DeadCellsMultiplayerX.Engine.Adapters.Heroes;

using dc.tool.weap;
using DeadCellsMultiplayerX.Engine.Adapters.Snapshots;
using StrikeInfo = Hashlink.Virtuals.virtual_animId_animSpd_area_breachBonus_canCrit_charge_coolDown_critMul_dynamicCharge_earlyCombo_fxId_fxProps_glowColor_hitFrame_lockCtrlAfter_onionSkinFrame_onionSkinOffX_power_props_sfxCharge_sfxHit_sfxProps_sfxRelease_;

internal static class BowReleaseState
{
    public static bool TryRestore(BaseBow bow, int cycle, double chargeFrames)
    {
        if (!double.IsFinite(chargeFrames) || chargeFrames < 0 || !HeroSyncNative.HasCycle(bow, cycle))
        {
            return false;
        }
        var chain = bow.wInfos?.strikeChain;
        if (chain == null || cycle >= chain.length)
        {
            return false;
        }
        StrikeInfo? info = AffectCodec.ToVirtual<StrikeInfo>(chain.getDyn(cycle));
        if (info == null || info.dynamicCharge is not (1 or 2 or 3))
        {
            return false;
        }
        _ = bow.set_cycle(cycle);
        bow.bowChargeF = chargeFrames;
        return true;
    }
}
