namespace DeadCellsMultiplayerX.Server.World.Heroes.Combat;

using System.Runtime.CompilerServices;
using dc;
using dc.en;
using dc.tool;
using dc.tool.atk;
using dc.tool.hero.weap;
using dc.tool.skill;
using dc.tool.weap;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Heroes;
using DeadCellsMultiplayerX.Gameplay.Items;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using DeadCellsMultiplayerX.Server.World.Mobs.Combat;
using HaxeProxy.Runtime;
using ModCore.Utilities;

internal sealed class ServerHeroCombat(Func<long> clock, MobTargeting aggro)
{
    private const int MAX_BOW_HOLD_FRAMES = 600;
    private const long BOW_TIMEOUT_MS = 12_000;
    private readonly Dictionary<BaseBow, (ServerHero Actor, double HoldFrames, long Deadline, ServerMobKillReports.Attack? Attack)> pendingBows = [];
    private readonly Dictionary<Weapon, ReleaseCue> releaseCues = [];
    private readonly ConditionalWeakTable<OldSkill, ServerMobKillReports.Attack> activeSkills = [];
    private readonly ConditionalWeakTable<OldSkill, ServerMobKillReports.Attack> releasedSkills = [];
    private readonly ConditionalWeakTable<Entity, ServerMobKillReports.Attack> emitters = [];
    private ServerMobKillReports.Attack? executingAttack;
    private Weapon? preparingWeapon;
    private bool weaponPrepared;

    private sealed record ReleaseCue(Action Publish, long Deadline, ServerMobKillReports.Attack? Attack, bool ChargedBow);

    public void RegisterHooks(HookGroup hooks)
    {
        hooks.Subscribe(
            () => Hook_OldSkill.prepare += this.Hook_OldSkill_prepare,
            () => Hook_OldSkill.prepare -= this.Hook_OldSkill_prepare
        );
        hooks.Subscribe(
            () => Hook_OldSkill.execute += this.Hook_OldSkill_execute,
            () => Hook_OldSkill.execute -= this.Hook_OldSkill_execute
        );
        hooks.Subscribe(
            () => Hook_Entity.init += this.Hook_Entity_init,
            () => Hook_Entity.init -= this.Hook_Entity_init
        );
        hooks.Subscribe(
            () => Hook_Entity.applyAttackResult += this.Hook_Entity_applyAttackResult,
            () => Hook_Entity.applyAttackResult -= this.Hook_Entity_applyAttackResult
        );
        hooks.Subscribe(
            () => Hook_Active.fixedUpdate += this.Hook_Active_fixedUpdate,
            () => Hook_Active.fixedUpdate -= this.Hook_Active_fixedUpdate
        );
        hooks.Subscribe(
            () => Hook_Grenade.fixedUpdate += this.Hook_Grenade_fixedUpdate,
            () => Hook_Grenade.fixedUpdate -= this.Hook_Grenade_fixedUpdate
        );
        hooks.Subscribe(
            () => Hook_Bullet.fixedUpdate += this.Hook_Bullet_fixedUpdate,
            () => Hook_Bullet.fixedUpdate -= this.Hook_Bullet_fixedUpdate
        );
        hooks.Subscribe(
            () => Hook_BeheadedWeaponsManager.onWeaponExecute += this.Hook_BeheadedWeaponsManager_onWeaponExecute,
            () => Hook_BeheadedWeaponsManager.onWeaponExecute -= this.Hook_BeheadedWeaponsManager_onWeaponExecute
        );
        hooks.Subscribe(
            () => Hook_BaseBow.dynamicChargeExecute += this.Hook_BaseBow_dynamicChargeExecute,
            () => Hook_BaseBow.dynamicChargeExecute -= this.Hook_BaseBow_dynamicChargeExecute
        );
        hooks.Subscribe(
            () => Hook_OldSkill.interrupt += this.Hook_OldSkill_interrupt,
            () => Hook_OldSkill.interrupt -= this.Hook_OldSkill_interrupt
        );
    }

    public HeroRejection ReleaseWeapon(ServerHero actor, WeaponExecuteData data, long nowMs,
        ServerMobKillReports.Attack? attack, Action publishRelease)
    {
        var hero = actor.Hero;
        var rejection = HeroActions.ResolveWeapon(hero, data.Slot, data.ItemPermanentId, out var weapon);
        var wasRejected = rejection != HeroRejection.None;
        if (wasRejected || weapon == null)
        {
            return rejection;
        }

        var getItemIdMatchesMoneyShooter = ItemCodec.GetItemId(weapon.item) == "MoneyShooter";
        if (getItemIdMatchesMoneyShooter)
        {
            return HeroRejection.ResourceAuthorityUnavailable;
        }
        if (attack != null)
        {
            attack.SourceItem = weapon.item;
        }

        return this.PrepareWeapon(actor, weapon, data.Slot, new(publishRelease, nowMs + BOW_TIMEOUT_MS, attack, false))
            ? HeroRejection.None : HeroRejection.NotReady;
    }

    public HeroRejection ReleaseSkill(ServerHero actor, SkillUseData data, ServerMobKillReports.Attack? attack)
    {
        var hero = actor.Hero;
        var rejection = HeroActions.ResolveSkill(hero, data.Slot, data.ItemPermanentId, out var skill);
        var wasCommitRejected = rejection != HeroRejection.None;
        if (wasCommitRejected)
        {
            return rejection;
        }

        var nativeSkill = skill?.skill;
        var item = hero.inventory.getActiveOn(data.Slot);
        if (nativeSkill == null || item == null)
        {
            return HeroRejection.ExecutionFailed;
        }
        if (attack != null)
        {
            attack.SourceItem = item;
        }
        var changesEquipment = item.hasTag("SingleUse".AsHaxeString()) || item.hasTag("TransformOnUse".AsHaxeString());
        if (!hero.activeSkillsManager.canUseActiveSkill(data.Slot))
        {
            return HeroRejection.NotReady;
        }
        this.activeSkills.Remove(nativeSkill, out var previous);
        if (attack != null)
        {
            this.activeSkills.Add(nativeSkill, attack);
        }
        var prepared = false;
        try
        {
            prepared = nativeSkill.prepare(null);
        }
        finally
        {
            var shouldRemove = !prepared && (!this.activeSkills.TryGetValue(nativeSkill, out var current) || ReferenceEquals(current, attack));
            if (shouldRemove)
            {
                this.activeSkills.Remove(nativeSkill);
                if (previous != null)
                {
                    this.activeSkills.Add(nativeSkill, previous);
                }
            }
        }
        if (!prepared)
        {
            return HeroRejection.NotReady;
        }
        if (changesEquipment)
        {
            actor.RetainEquipmentUntilRelease(nativeSkill);
        }
        return HeroRejection.None;
    }

    public HeroRejection ReleaseBow(ServerHero actor, BowReleaseData data, long nowMs,
        ServerMobKillReports.Attack? attack, Action publishRelease)
    {
        var rejection = HeroActions.ResolveWeapon(actor.Hero, data.Slot, data.ItemPermanentId, out var weapon);
        var wasExecutionRejected = rejection != HeroRejection.None;
        if (wasExecutionRejected)
        {
            return rejection;
        }
        if (weapon is not BaseBow bow)
        {
            return HeroRejection.UnsupportedKind;
        }
        var cannotReleaseBow = !double.IsFinite(data.ChargeFrames) || data.ChargeFrames < 0
            || bow.get_curSkillInf()?.dynamicCharge is not (1 or 2 or 3)
            || this.pendingBows.ContainsKey(bow);
        if (cannotReleaseBow)
        {
            return HeroRejection.InvalidRequest;
        }

        if (attack != null)
        {
            attack.SourceItem = bow.item;
        }
        if (!this.PrepareWeapon(actor, bow, data.Slot, new(publishRelease, nowMs + BOW_TIMEOUT_MS, attack, true)))
        {
            return HeroRejection.NotReady;
        }

        if (bow.isCharging())
        {
            this.pendingBows.Add(bow, (actor, System.Math.Min(data.ChargeFrames, MAX_BOW_HOLD_FRAMES), nowMs + BOW_TIMEOUT_MS, attack));
        }
        return HeroRejection.None;
    }

    public void Tick(long nowMs)
    {
        foreach (var (weapon, cue) in this.releaseCues)
        {
            var shouldRemoveNow = weapon.destroyed || nowMs >= cue.Deadline;
            if (shouldRemoveNow)
            {
                this.releaseCues.Remove(weapon);
                cue.Attack?.Interrupt();
            }
        }
        var pendingBowsIsEmpty = this.pendingBows.Count == 0;
        if (pendingBowsIsEmpty)
        {
            return;
        }

        foreach (var (bow, release) in this.pendingBows.ToArray())
        {
            var isBowReleaseInvalid = bow.destroyed || !release.Actor.IsAlive || !ReferenceEquals(bow.owner, release.Actor.Hero)
                || !bow.isCharging();
            if (isBowReleaseInvalid)
            {
                this.pendingBows.Remove(bow);
                release.Attack?.Interrupt();
                continue;
            }

            var timedOut = nowMs >= release.Deadline || !release.Actor.CombatEnabled;
            var shouldReleaseBowCharge = timedOut || bow.bowChargeF >= release.HoldFrames;
            if (shouldReleaseBowCharge)
            {
                this.pendingBows.Remove(bow);
                using var heroContext = HeroContextScope.Enter(release.Actor.Level?.game, release.Actor.Hero);
                var skill = bow.get_curSkill();
                if (!timedOut)
                {
                    this.RunWithAttack(release.Attack, () => bow.dynamicChargeExecute());
                }
                else
                {
                    release.Attack?.Interrupt();
                }
                skill?.interrupt();
            }
        }
    }

    public void Clear()
    {
        this.pendingBows.Clear();
        this.releaseCues.Clear();
        this.activeSkills.Clear();
        this.releasedSkills.Clear();
        this.emitters.Clear();
    }

    private bool PrepareWeapon(ServerHero actor, Weapon weapon, int slot, ReleaseCue cue)
    {
        this.releaseCues.TryGetValue(weapon, out var previous);
        this.releaseCues[weapon] = cue;
        var prepared = false;
        try
        {
            prepared = this.PrepareNativeWeapon(actor.Hero, weapon, slot);
            return prepared;
        }
        finally
        {
            var shouldRemove3 = !prepared && this.releaseCues.TryGetValue(weapon, out var current)
                && ReferenceEquals(current, cue);
            if (shouldRemove3)
            {
                if (previous != null)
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
        var cue = this.releaseCues.GetValueOrDefault(weapon);
        this.RunWithAttack(cue?.Attack, () => orig(self, weapon));
        this.PublishRelease(weapon);
        if (cue is { ChargedBow: false } && !ReferenceEquals(cue.Attack, this.executingAttack))
        {
            cue.Attack?.Executed(clock());
        }
    }

    private bool PrepareNativeWeapon(Hero hero, Weapon weapon, int slot)
    {
        var hasPreparingWeapon = this.preparingWeapon != null;
        if (hasPreparingWeapon)
        {
            return false;
        }

        var manager = hero.weaponsManager;
        // The owner confirmed this input; the server Hero never polls the physical button-up.
        weapon.requireRelease = false;
        var cannotUseWeaponOrNotTryToUse = !manager.canUseWeapon(weapon, hero, slot, Ref<bool>.In(true), null) || !weapon.tryToUse();
        if (cannotUseWeaponOrNotTryToUse)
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
        var preparedAndWeaponMatchesPreparingWeapon = prepared && this.preparingWeapon != null && skill is WeaponSkill weaponSkill
            && ReferenceEquals(weaponSkill.weapon, this.preparingWeapon);
        if (preparedAndWeaponMatchesPreparingWeapon)
        {
            this.weaponPrepared = true;
        }
        return prepared;
    }

    private void Hook_OldSkill_execute(Hook_OldSkill.orig_execute orig, OldSkill skill, double? ratio)
    {
        this.activeSkills.Remove(skill, out var attack);
        var weapon = attack == null ? (skill as WeaponSkill)?.weapon : null;
        if (weapon != null
            && this.releaseCues.GetValueOrDefault(weapon) is { ChargedBow: false } cue)
        {
            attack = cue.Attack;
        }
        if (attack != null)
        {
            this.releasedSkills.AddOrUpdate(skill, attack);
        }
        this.RunWithAttack(attack, () => orig(skill, ratio));
        attack?.Executed(clock());
    }

    private void Hook_Entity_applyAttackResult(Hook_Entity.orig_applyAttackResult orig, Entity target, AttackData hit)
    {
        if (target is not Mob mob)
        {
            orig(target, hit);
            return;
        }
        if (!MobDamage.IsDirectHeroAttack(mob, hit))
        {
            aggro.MeasureMobDamage(mob, hit.source, () => orig(target, hit));
            return;
        }

        var action = this.executingAttack;
        var skill = action == null ? hit.sourceWeapon?.get_curSkill() : null;
        if (skill != null)
        {
            this.releasedSkills.TryGetValue(skill, out action);
        }
        var actionIsMissingOrNotHeroMatchesSource = action == null || clock() >= action.ExpiresAtMs || !ReferenceEquals(action.Actor.Hero, hit.source);
        if (actionIsMissingOrNotHeroMatchesSource)
        {
            aggro.MeasureMobDamage(mob, hit.source, () => orig(target, hit));
            return;
        }

        // Keep the native hit pipeline and defer its HP change to the client's damage report.
        var damage = hit.finalDmg;
        hit.finalDmg = 0;
        try
        {
            orig(target, hit);
        }
        finally
        {
            hit.finalDmg = damage;
        }
    }

    private void Hook_BaseBow_dynamicChargeExecute(Hook_BaseBow.orig_dynamicChargeExecute orig, BaseBow self)
    {
        var attack = this.releaseCues.GetValueOrDefault(self)?.Attack ?? this.executingAttack;
        this.RunWithAttack(attack, () => orig(self));
        this.PublishRelease(self);
        attack?.Executed(clock());
    }

    private void Hook_OldSkill_interrupt(Hook_OldSkill.orig_interrupt orig, OldSkill self)
    {
        var charging = self.chargeF > 0;
        orig(self);
        var shouldRemove4 = charging && self.chargeF <= 0;
        if (shouldRemove4)
        {
            if (this.activeSkills.Remove(self, out var attack))
            {
                attack.Interrupt();
            }
            if (self is WeaponSkill skill && skill.weapon != null && this.releaseCues.Remove(skill.weapon, out var cue))
            {
                cue.Attack?.Interrupt();
            }
        }
    }

    private void PublishRelease(Weapon weapon)
    {
        if (this.releaseCues.Remove(weapon, out var cue))
        {
            cue.Publish();
        }
    }

    private void Hook_Entity_init(Hook_Entity.orig_init orig, Entity entity)
    {
        var attack = this.executingAttack;
        if (attack != null)
        {
            var entityMatchesRange = entity is Bullet or Grenade or AnathemaProjectile or Active;
            if (entityMatchesRange)
            {
                this.emitters.AddOrUpdate(entity, attack);
                var entityDoesNotMatch = entity is not Active;
                if (entityDoesNotMatch)
                {
                    attack.TrackProjectile(entity);
                }
            }
        }
        orig(entity);
    }

    private void Hook_Active_fixedUpdate(Hook_Active.orig_fixedUpdate orig, Active self)
        => this.RunWithAttack(this.FindEmitterAttack(self), () => orig(self));

    private void Hook_Grenade_fixedUpdate(Hook_Grenade.orig_fixedUpdate orig, Grenade self)
        => this.RunWithAttack(this.FindEmitterAttack(self), () => orig(self));

    private void Hook_Bullet_fixedUpdate(Hook_Bullet.orig_fixedUpdate orig, Bullet self)
        => this.RunWithAttack(this.FindEmitterAttack(self), () => orig(self));

    private ServerMobKillReports.Attack? FindEmitterAttack(Entity entity)
        => this.emitters.TryGetValue(entity, out var attack) ? attack : null;

    private void RunWithAttack(ServerMobKillReports.Attack? attack, Action execute)
    {
        var attackIsMissing = attack == null;
        if (attackIsMissing)
        {
            execute();
            return;
        }

        var previous = this.executingAttack;
        this.executingAttack = attack;
        try
        {
            execute();
        }
        finally
        {
            this.executingAttack = previous;
        }
    }
}
