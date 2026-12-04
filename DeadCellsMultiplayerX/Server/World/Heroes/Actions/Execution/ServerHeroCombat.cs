namespace DeadCellsMultiplayerX.Server.World.Heroes.Actions.Execution;

using dc.en;
using dc.tool;
using dc.tool.hero.weap;
using dc.tool.skill;
using dc.tool.weap;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using HaxeProxy.Runtime;
using ModCore.Utilities;

internal sealed class ServerHeroCombat(ServerHeroCombatVisuals visuals)
{
    private const int MAX_BOW_HOLD_FRAMES = 600;
    private const long BOW_TIMEOUT_MS = 12_000;
    private readonly Dictionary<BaseBow, (ServerHero Actor, double HoldFrames, long Deadline)> pendingBows = [];
    private readonly Dictionary<Weapon, (Action Publish, long Deadline)> releaseCues = [];
    private Weapon? preparingWeapon;
    private bool weaponPrepared;

    public void RegisterHooks(HookGroup hooks)
    {
        hooks.Subscribe(() => Hook_OldSkill.prepare += this.Hook_OldSkill_prepare,
            () => Hook_OldSkill.prepare -= this.Hook_OldSkill_prepare);
        hooks.Subscribe(
            () => Hook_BeheadedWeaponsManager.onWeaponExecute += this.Hook_BeheadedWeaponsManager_onWeaponExecute,
            () => Hook_BeheadedWeaponsManager.onWeaponExecute -= this.Hook_BeheadedWeaponsManager_onWeaponExecute);
        hooks.Subscribe(() => Hook_BaseBow.dynamicChargeExecute += this.Hook_BaseBow_dynamicChargeExecute,
            () => Hook_BaseBow.dynamicChargeExecute -= this.Hook_BaseBow_dynamicChargeExecute);
        hooks.Subscribe(() => Hook_OldSkill.interrupt += this.Hook_OldSkill_interrupt,
            () => Hook_OldSkill.interrupt -= this.Hook_OldSkill_interrupt);
    }

    public HeroRejection ReleaseWeapon(ServerHero actor, WeaponExecuteData data, long nowMs, Action publishRelease)
    {
        var hero = actor.Hero;
        var rejection = HeroSyncNative.ResolveWeapon(hero, data.Slot, data.ItemPermanentId, out var weapon);
        if (rejection != HeroRejection.None || weapon == null)
        {
            return rejection;
        }

        if (ItemCodec.GetItemId(weapon.item) == "MoneyShooter")
        {
            return HeroRejection.ResourceAuthorityUnavailable;
        }

        return this.PrepareWeapon(actor, weapon, data.Slot, nowMs, publishRelease)
            ? HeroRejection.None : HeroRejection.NotReady;
    }

    public HeroRejection ReleaseSkill(ServerHero actor, SkillUseData data)
    {
        var hero = actor.Hero;
        var rejection = HeroSyncNative.ResolveSkill(hero, data.Slot, data.ItemPermanentId, out var skill);
        if (rejection != HeroRejection.None)
        {
            return rejection;
        }

        var nativeSkill = skill?.skill;
        var item = hero.inventory.getActiveOn(data.Slot);
        if (nativeSkill == null || item == null)
        {
            return HeroRejection.ExecutionFailed;
        }
        var changesEquipment = item.hasTag("SingleUse".AsHaxeString()) || item.hasTag("TransformOnUse".AsHaxeString());
        if (!visuals.Capture(actor, () => hero.activeSkillsManager.canUseActiveSkill(data.Slot) && nativeSkill.prepare(null)))
        {
            return HeroRejection.NotReady;
        }
        if (changesEquipment)
        {
            actor.RetainEquipmentUntilRelease(nativeSkill);
        }
        return HeroRejection.None;
    }

    public HeroRejection ReleaseBow(ServerHero actor, BowReleaseData data, long nowMs, Action publishRelease)
    {
        var rejection = HeroSyncNative.ResolveWeapon(actor.Hero, data.Slot, data.ItemPermanentId, out var weapon);
        if (rejection != HeroRejection.None)
        {
            return rejection;
        }
        if (weapon is not BaseBow bow)
        {
            return HeroRejection.UnsupportedKind;
        }
        if (!double.IsFinite(data.ChargeFrames) || data.ChargeFrames < 0
            || bow.get_curSkillInf()?.dynamicCharge is not (1 or 2 or 3)
            || this.pendingBows.ContainsKey(bow))
        {
            return HeroRejection.InvalidRequest;
        }

        if (!this.PrepareWeapon(actor, bow, data.Slot, nowMs, publishRelease))
        {
            return HeroRejection.NotReady;
        }

        if (bow.isCharging())
        {
            this.pendingBows.Add(bow, (actor, Math.Min(data.ChargeFrames, MAX_BOW_HOLD_FRAMES), nowMs + BOW_TIMEOUT_MS));
        }
        return HeroRejection.None;
    }

    public void Tick(long nowMs)
    {
        foreach (var (weapon, cue) in this.releaseCues)
        {
            if (weapon.destroyed || nowMs >= cue.Deadline)
            {
                this.releaseCues.Remove(weapon);
            }
        }
        if (this.pendingBows.Count == 0)
        {
            return;
        }

        foreach (var (bow, release) in this.pendingBows.ToArray())
        {
            if (bow.destroyed || !release.Actor.IsAlive || !ReferenceEquals(bow.owner, release.Actor.Hero)
                || !bow.isCharging())
            {
                this.pendingBows.Remove(bow);
                continue;
            }

            var timedOut = nowMs >= release.Deadline || !release.Actor.CombatEnabled;
            if (timedOut || bow.bowChargeF >= release.HoldFrames)
            {
                this.pendingBows.Remove(bow);
                using var heroContext = HeroContextScope.Enter(release.Actor.Level?.game, release.Actor.Hero);
                visuals.Capture(release.Actor, () =>
                {
                    var skill = bow.get_curSkill();
                    if (!timedOut)
                    {
                        bow.dynamicChargeExecute();
                    }
                    skill?.interrupt();
                    return true;
                });
            }
        }
    }

    public void Clear()
    {
        this.pendingBows.Clear();
        this.releaseCues.Clear();
    }

    private bool PrepareWeapon(ServerHero actor, Weapon weapon, int slot, long nowMs, Action publishRelease)
    {
        var hadPrevious = this.releaseCues.TryGetValue(weapon, out var previous);
        this.releaseCues[weapon] = (publishRelease, nowMs + BOW_TIMEOUT_MS);
        var prepared = false;
        try
        {
            prepared = visuals.Capture(actor, () => this.PrepareNativeWeapon(actor.Hero, weapon, slot));
            return prepared;
        }
        finally
        {
            if (!prepared && this.releaseCues.TryGetValue(weapon, out var current)
                && ReferenceEquals(current.Publish, publishRelease))
            {
                if (hadPrevious)
                {
                    this.releaseCues[weapon] = previous;
                }
                else
                {
                    this.releaseCues.Remove(weapon);
                }
            }
        }
    }

    private void Hook_BeheadedWeaponsManager_onWeaponExecute(Hook_BeheadedWeaponsManager.orig_onWeaponExecute orig,
        BeheadedWeaponsManager self, Weapon weapon)
    {
        orig(self, weapon);
        this.PublishRelease(weapon);
    }

    private bool PrepareNativeWeapon(Hero hero, Weapon weapon, int slot)
    {
        if (this.preparingWeapon != null)
        {
            return false;
        }

        var manager = hero.weaponsManager;
        // The owner confirmed this input; the server Hero never polls the physical button-up.
        weapon.requireRelease = false;
        if (!manager.canUseWeapon(weapon, hero, slot, Ref<bool>.In(true), null) || !weapon.tryToUse())
        {
            return false;
        }

        var speed = manager.getWeaponAttackSpeed(weapon);
        manager.onWeaponUse(weapon, slot);
        this.preparingWeapon = weapon;
        this.weaponPrepared = false;
        try
        {
            weapon.prepare(speed);
            return this.weaponPrepared;
        }
        finally
        {
            this.preparingWeapon = null;
        }
    }

    private bool Hook_OldSkill_prepare(Hook_OldSkill.orig_prepare orig, OldSkill skill, int? data)
    {
        var prepared = orig(skill, data);
        if (prepared && this.preparingWeapon != null && skill is WeaponSkill weaponSkill
            && ReferenceEquals(weaponSkill.weapon, this.preparingWeapon))
        {
            this.weaponPrepared = true;
        }
        return prepared;
    }

    private void Hook_BaseBow_dynamicChargeExecute(Hook_BaseBow.orig_dynamicChargeExecute orig, BaseBow self)
    {
        orig(self);
        this.PublishRelease(self);
    }

    private void Hook_OldSkill_interrupt(Hook_OldSkill.orig_interrupt orig, OldSkill self)
    {
        var charging = self.chargeF > 0;
        orig(self);
        if (charging && self is WeaponSkill skill && skill.weapon != null && self.chargeF <= 0)
        {
            this.releaseCues.Remove(skill.weapon);
        }
    }

    private void PublishRelease(Weapon weapon)
    {
        if (this.releaseCues.Remove(weapon, out var cue))
        {
            cue.Publish();
        }
    }
}
