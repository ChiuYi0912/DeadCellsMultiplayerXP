namespace DeadCellsMultiplayerX.Engine.Hooks.Client;

using dc.tool;
using dc.tool.hero;
using dc.tool.hero.weap;
using dc.tool.weap;

internal interface IClientActionHookSink
{
    public void OnActiveSkill(
        Hook_HeroActiveSkillsManager.orig_onActiveSkill orig,
        HeroActiveSkillsManager self,
        int id,
        double ratio);

    public void OnWeaponExecute(
        Hook_BeheadedWeaponsManager.orig_onWeaponExecute orig,
        BeheadedWeaponsManager self,
        Weapon weapon);

    public void OnBowRelease(Hook_BaseBow.orig_dynamicChargeExecute orig, BaseBow self);

    public void OnShieldChargeStart(
        Hook_BaseShield.orig_onShieldChargeStart orig,
        BaseShield self);

    public void OnShieldReleased(
        Hook_BaseShield.orig_onShieldReleased orig,
        BaseShield self);

    public void OnStartParry(
        Hook_BaseShield.orig_startParry orig,
        BaseShield self);

    public void OnShieldEndParry(
        Hook_BaseShield.orig_onShieldEndParry orig,
        BaseShield self);
}
