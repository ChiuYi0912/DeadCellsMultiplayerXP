namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

using dc.en;
using dc.tool;
using dc.tool.hero;
using dc.tool.hero.weap;
using dc.tool.skill;
using dc.tool.weap;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Heroes;
using ModCore.Utilities;
using WeaponSkillInfo = Hashlink.Virtuals.virtual_animId_animSpd_area_breachBonus_canCrit_charge_coolDown_critMul_dynamicCharge_earlyCombo_fxId_fxProps_glowColor_hitFrame_lockCtrlAfter_onionSkinFrame_onionSkinOffX_power_props_sfxCharge_sfxHit_sfxProps_sfxRelease_;

internal sealed class HeroEquipmentActions(
    LocalHeroActionRecorder actions, HeroAttackOrigins origins, GuestGameSession session) : IOnHeroGenerationChanged
{
    private readonly Dictionary<BaseShield, ShieldState> shields = [with(ReferenceEqualityComparer.Instance)];
    private long nextActionId;
    private readonly Dictionary<OldSkill, long> preparing = [with(ReferenceEqualityComparer.Instance)];
    private BaseBow? releasingBow;
    private sealed class ShieldState
    {
        public bool Holding { get; set; }
        public bool Parrying { get; set; }
    }

    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(() => Hook_OldSkill.prepare += this.Hook_OldSkill_prepare,
            () => Hook_OldSkill.prepare -= this.Hook_OldSkill_prepare);
        group.Subscribe(() => Hook_OldSkill.interrupt += this.Hook_OldSkill_interrupt,
            () => Hook_OldSkill.interrupt -= this.Hook_OldSkill_interrupt);
        group.Subscribe(() => Hook_OldSkill.onDispose += this.Hook_OldSkill_onDispose,
            () => Hook_OldSkill.onDispose -= this.Hook_OldSkill_onDispose);
        group.Subscribe(
            () => Hook_HeroActiveSkillsManager.onActiveSkill += this.Hook_HeroActiveSkillsManager_onActiveSkill,
            () => Hook_HeroActiveSkillsManager.onActiveSkill -= this.Hook_HeroActiveSkillsManager_onActiveSkill);
        group.Subscribe(
            () => Hook_BeheadedWeaponsManager.onWeaponExecute += this.Hook_BeheadedWeaponsManager_onWeaponExecute,
            () => Hook_BeheadedWeaponsManager.onWeaponExecute -= this.Hook_BeheadedWeaponsManager_onWeaponExecute);
        group.Subscribe(
            () => Hook_BaseBow.dynamicChargeExecute += this.Hook_BaseBow_dynamicChargeExecute,
            () => Hook_BaseBow.dynamicChargeExecute -= this.Hook_BaseBow_dynamicChargeExecute);
        group.Subscribe(
            () => Hook_BaseShield.onShieldChargeStart += this.Hook_BaseShield_onShieldChargeStart,
            () => Hook_BaseShield.onShieldChargeStart -= this.Hook_BaseShield_onShieldChargeStart);
        group.Subscribe(
            () => Hook_BaseShield.onShieldReleased += this.Hook_BaseShield_onShieldReleased,
            () => Hook_BaseShield.onShieldReleased -= this.Hook_BaseShield_onShieldReleased);
        group.Subscribe(
            () => Hook_BaseShield.startParry += this.Hook_BaseShield_startParry,
            () => Hook_BaseShield.startParry -= this.Hook_BaseShield_startParry);
        group.Subscribe(
            () => Hook_BaseShield.onShieldEndParry += this.Hook_BaseShield_onShieldEndParry,
            () => Hook_BaseShield.onShieldEndParry -= this.Hook_BaseShield_onShieldEndParry);

        group.Subscribe(
            () => Hook_OldSkill.execute += this.Hook_OldSkill_execute,
            () => Hook_OldSkill.execute -= this.Hook_OldSkill_execute
        );
        group.Subscribe(
            () => Hook_Weapon.dynOnFxFrame += this.Hook_Weapon_dynOnFxFrame,
            () => Hook_Weapon.dynOnFxFrame -= this.Hook_Weapon_dynOnFxFrame
        );
        group.Listen(this);
    }

    void IOnHeroGenerationChanged.OnHeroGenerationChanged(IOnHeroGenerationChanged.Change change)
    {
        var sourceMatchesActions = change.Source == actions;
        if (sourceMatchesActions)
        {
            this.preparing.Clear();
            this.shields.Clear();
        }
    }

    private bool Hook_OldSkill_prepare(Hook_OldSkill.orig_prepare orig, OldSkill skill, int? data)
    {
        if (skill.owner is not Hero hero)
        {
            return orig(skill, data);
        }

        var cannotRecordOrIsNotEquipmentSkill = !actions.CanRecord(hero) || !IsEquipmentSkill(hero, skill);
        if (cannotRecordOrIsNotEquipmentSkill)
        {
            return orig(skill, data);
        }

        actions.ObserveLevel(hero);
        if (this.preparing.ContainsKey(skill))
        {
            return orig(skill, data);
        }
        var active = origins.Current;
        var action = active != null && ReferenceEquals(origins.FromSkill(skill), active)
            ? active : new HeroAttack(++this.nextActionId, actions.Generation);
        var id = action.Id;
        this.preparing.Add(skill, id);
        origins.Remember(skill, action);
        var accepted = false;
        try
        {
            accepted = orig(skill, data);
            return accepted;
        }
        finally
        {
            var shouldRemove = !accepted && this.preparing.GetValueOrDefault(skill) == id;
            if (shouldRemove)
            {
                this.preparing.Remove(skill);
                origins.Forget(skill);
            }
        }
    }

    private static bool IsEquipmentSkill(Hero hero, OldSkill skill)
    {
        if (skill is WeaponSkill weaponSkill)
        {
            var item = weaponSkill.weapon?.item;
            return item != null && item.posID is >= 0 and <= 1
                && ReferenceEquals(hero.inventory.getEquippedWeaponOn(item.posID), item);
        }

        for (var slot = 0; slot < System.Math.Min(2, hero.inventory.nbActives); slot++)
        {
            var item = hero.inventory.getActiveOn(slot);
            var hasItemAndGetOldSkillMatchesSkill = item != null && ReferenceEquals(hero.activeSkillsManager.getOldSkill(item), skill);
            if (hasItemAndGetOldSkillMatchesSkill)
            {
                return true;
            }
        }
        return false;
    }

    private void Hook_OldSkill_interrupt(Hook_OldSkill.orig_interrupt orig, OldSkill skill)
    {
        var before = skill.chargeF;
        orig(skill);
        var beforeIsPositive = before > 0;
        if (beforeIsPositive && skill.chargeF <= 0 && skill.owner is Hero hero && actions.CanRecord(hero)
            && this.preparing.Remove(skill, out var id))
        {
            actions.RecordCommand(hero, new HeroActionCancelledData(), id);
        }
    }

    private void Hook_OldSkill_onDispose(Hook_OldSkill.orig_onDispose orig, OldSkill self)
    {
        this.preparing.Remove(self);
        origins.Forget(self);
        orig(self);
    }

    private HeroAttack MarkReleased(OldSkill? skill)
    {
        var id = skill != null && this.preparing.Remove(skill, out var prepared) ? prepared : ++this.nextActionId;
        var action = new HeroAttack(id, actions.Generation);
        if (skill != null)
        {
            origins.Remember(skill, action);
        }
        return action;
    }

    private void Hook_HeroActiveSkillsManager_onActiveSkill(Hook_HeroActiveSkillsManager.orig_onActiveSkill orig,
        HeroActiveSkillsManager self, int id, double ratio)
    {
        var hero = self.hero;
        var item = hero != null && actions.CanRecord(hero) && id is >= 0 and <= 1 ? hero.inventory.getActiveOn(id) : null;
        if (hero == null || item == null)
        {
            orig(self, id, ratio);
            return;
        }

        var generation = actions.ObserveLevel(hero);
        var permanentId = item.permanentId;
        var action = this.MarkReleased(self.getOldSkill(item));
        var pose = HeroActions.CaptureExecutionState(hero);
        var requiredLoadout = item.hasTag("SingleUse".AsHaxeString()) || item.hasTag("TransformOnUse".AsHaxeString())
            ? LocalHeroSnapshot.CollectLoadout(hero) : null;
        origins.RunAs(hero, () => orig(self, id, ratio), action);
        var canRecordActiveSkill = generation == actions.Generation && ReferenceEquals(actions.LocalLevel, hero._level);
        if (canRecordActiveSkill)
        {
            _ = actions.RecordCommand(hero, new SkillUseData { Slot = id, ItemPermanentId = permanentId },
                action.Id, pose, requiredLoadout);
        }
    }

    private void Hook_BeheadedWeaponsManager_onWeaponExecute(Hook_BeheadedWeaponsManager.orig_onWeaponExecute orig,
        BeheadedWeaponsManager self, Weapon weapon)
    {
        if (ReferenceEquals(weapon, this.releasingBow))
        {
            orig(self, weapon);
            return;
        }
        var hero = self.hero;
        var item = hero != null && actions.CanRecord(hero) ? weapon.item : null;
        var slot = item?.posID ?? -1;
        if (hero == null || item == null || slot is < 0 or > 1)
        {
            orig(self, weapon);
            return;
        }

        var generation = actions.ObserveLevel(hero);
        var cycle = weapon.get_cycle();
        var permanentId = item.permanentId;
        var action = this.MarkReleased(weapon.get_curSkill());
        var pose = HeroActions.CaptureExecutionState(hero);
        origins.RunAs(hero, () => orig(self, weapon), action);
        var canRecordWeaponExecution = generation == actions.Generation && ReferenceEquals(actions.LocalLevel, hero._level);
        if (canRecordWeaponExecution)
        {
            _ = actions.RecordCommand(hero, new WeaponExecuteData { Slot = slot, ItemPermanentId = permanentId, Cycle = cycle },
                action.Id, pose);
        }
    }

    private void Hook_BaseShield_onShieldChargeStart(Hook_BaseShield.orig_onShieldChargeStart orig, BaseShield self)
    {
        orig(self);
        this.RecordShield(self, ShieldIntentKind.HoldStart);
    }

    private void Hook_BaseBow_dynamicChargeExecute(Hook_BaseBow.orig_dynamicChargeExecute orig, BaseBow self)
    {
        var hero = self.owner;
        var item = self.item;
        if (hero == null || !actions.IsLocalHero(hero)
            || item == null || item.posID is < 0 or > 1)
        {
            orig(self);
            return;
        }
        var data = new BowReleaseData
        {
            Slot = item.posID,
            ItemPermanentId = item.permanentId,
            Cycle = self.get_cycle(),
            ChargeFrames = self.bowChargeF,
        };
        var generation = actions.ObserveLevel(hero);
        var action = this.MarkReleased(self.get_curSkill());
        var pose = HeroActions.CaptureExecutionState(hero);
        var world = session.ClientWorld;
        var level = hero._level;
        var previous = this.releasingBow;
        this.releasingBow = self;
        try
        {
            origins.RunAs(hero, () => orig(self), action);
        }
        finally
        {
            this.releasingBow = previous;
        }
        var canRecordBowRelease = generation == actions.Generation && ReferenceEquals(world, session.ClientWorld)
            && ReferenceEquals(level, hero._level);
        if (canRecordBowRelease)
        {
            _ = actions.RecordCommand(hero, data, action.Id, pose);
        }
    }

    private void Hook_BaseShield_onShieldReleased(Hook_BaseShield.orig_onShieldReleased orig, BaseShield self)
    {
        orig(self);
        this.RecordShield(self, ShieldIntentKind.HoldEnd);
    }

    private void Hook_BaseShield_startParry(Hook_BaseShield.orig_startParry orig, BaseShield self)
    {
        orig(self);
        this.RecordShield(self, ShieldIntentKind.ParryStart);
    }

    private void Hook_BaseShield_onShieldEndParry(Hook_BaseShield.orig_onShieldEndParry orig, BaseShield self)
    {
        orig(self);
        this.RecordShield(self, ShieldIntentKind.ParryEnd);
    }

    private void RecordShield(BaseShield shield, ShieldIntentKind phase)
    {
        var hero = actions.LocalHero;
        if (shield == null || shield.destroyed
            || hero == null || !actions.CanRecord(hero) || !ReferenceEquals(shield.owner, hero)
            || shield.item == null)
        {
            return;
        }

        var posIDOutsideRange = shield.item.posID is < 0 or > 1;
        if (posIDOutsideRange)
        {
            return;
        }
        if (!this.shields.TryGetValue(shield, out var state))
        {
            this.shields.Add(shield, state = new ShieldState());
        }
        var cannotRecordShield = (phase == ShieldIntentKind.HoldStart && state.Holding)
            || (phase == ShieldIntentKind.ParryStart && state.Parrying)
            || (phase == ShieldIntentKind.ParryEnd && !state.Parrying);
        if (cannotRecordShield)
        {
            return;
        }
        if (!actions.RecordCommand(hero, new ShieldControlData
        { Slot = shield.item.posID, ItemPermanentId = shield.item.permanentId, Phase = phase }))
        {
            return;
        }

        // Only accepted commands advance deduplication. HoldEnd intentionally remains repeatable.
        switch (phase)
        {
            case ShieldIntentKind.HoldStart:
                state.Holding = true;
                break;
            case ShieldIntentKind.HoldEnd:
                state.Holding = false;
                break;
            case ShieldIntentKind.ParryStart:
                state.Parrying = true;
                break;
            case ShieldIntentKind.ParryEnd:
                state.Parrying = false;
                break;
            default:
                break;
        }
    }

    private void Hook_OldSkill_execute(Hook_OldSkill.orig_execute orig, OldSkill skill, double? ratio)
    {
        if (skill.owner is Hero hero)
        {
            var skillAndCanRecord = (skill is WeaponSkill || this.preparing.ContainsKey(skill)) && actions.CanRecord(hero);
            if (skillAndCanRecord)
            {
                origins.RunAs(hero, () => orig(skill, ratio), origins.FromSkill(skill));
                return;
            }
        }
        orig(skill, ratio);
    }

    private void Hook_Weapon_dynOnFxFrame(Hook_Weapon.orig_dynOnFxFrame orig, Weapon weapon,
        WeaponSkill skill, WeaponSkillInfo info)
    {
        var hero = weapon.owner;
        var hasHeroAndCanRecordNow = hero != null && actions.CanRecord(hero);
        if (hasHeroAndCanRecordNow)
        {
            origins.RunAs(hero, () => orig(weapon, skill, info), origins.FromSkill(skill));
            return;
        }
        orig(weapon, skill, info);
    }
}
