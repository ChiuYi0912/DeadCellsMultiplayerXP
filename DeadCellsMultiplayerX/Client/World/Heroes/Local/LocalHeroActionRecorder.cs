namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

using System.Runtime.CompilerServices;
using dc;
using dc.en;
using dc.tool;
using dc.tool.atk;
using dc.tool.hero;
using dc.tool.hero.weap;
using dc.tool.skill;
using dc.tool.weap;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Loadout;
using DeadCellsMultiplayerX.Contracts.MobBehavior;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Behavior;
using DeadCellsMultiplayerX.Engine.Hooks.Heroes;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Engine.Utilities;
using DeadCellsMultiplayerX.Networking.HeroMessages;
using ModCore.Utilities;
using Serilog;

internal sealed partial class LocalHeroActionRecorder(GuestGameSession session) : IDisposable
{
    private static readonly ILogger Logger = Log.ForContext<LocalHeroActionRecorder>();

    private void RegisterHooks(HookGroup group)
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

        this.RegisterVisualEffectHooks(group);
        this.RegisterParticleEffectHooks(group);
        this.RegisterCombatVisualHooks(group);
        group.Subscribe(() => Hook_Mob.onDie += this.Hook_Mob_onDie,
            () => Hook_Mob.onDie -= this.Hook_Mob_onDie);
        group.Subscribe(() => Hook_Entity.applyAttackResult += this.Hook_Entity_applyAttackResult,
            () => Hook_Entity.applyAttackResult -= this.Hook_Entity_applyAttackResult);
        new HeroAttackHooks(this.OwnsTarget, this.ObserveHit, this.OwnsAttack).RegisterHooks(group);
        group.Subscribe(
            () => Hook_BaseShield.onShieldBlock += this.Hook_BaseShield_onShieldBlock,
            () => Hook_BaseShield.onShieldBlock -= this.Hook_BaseShield_onShieldBlock);
        group.Subscribe(() => Hook_OldMobSkill.execute += this.Hook_OldMobSkill_execute,
            () => Hook_OldMobSkill.execute -= this.Hook_OldMobSkill_execute);
        group.Subscribe(() => Hook_Entity.init += this.Hook_Entity_init,
            () => Hook_Entity.init -= this.Hook_Entity_init);
    }

    private readonly GuestGameSession session = session;
    private readonly Dictionary<BaseShield, ShieldState> shields = [with(ReferenceEqualityComparer.Instance)];
    private readonly HookGroup hooks = new();
    private bool initialized;
    private bool disposed;
    private int generation;
    private dc.pr.Level? localLevel;
    private long nextActionId;
    private readonly Dictionary<OldSkill, long> preparing = [with(ReferenceEqualityComparer.Instance)];
    private BaseBow? releasingBow;
    private AttackData? observedAttack;
    private MobAttackResultKind? shieldResult;
    private MobModifierEvent? executingAction;
    private Mob? executingMob;
    private readonly ConditionalWeakTable<Entity, MobModifierEvent> projectileActions = [];
    private readonly ConditionalWeakTable<MobModifierEvent, StrongBox<int>> hitIndices = [];

    private sealed class ShieldState
    {
        public bool Holding { get; set; }
        public bool Parrying { get; set; }
    }

    internal HeroCommandQueue Commands { get; } = new();
    internal Hero? LocalHero { get; private set; }

    public void Init()
    {
        ObjectDisposedException.ThrowIf(this.disposed || this.session.IsDisposed, this);
        if (this.initialized)
        {
            return;
        }
        this.initialized = true;
        this.LocalHero = GuestGameSession.Game?.hero;
        this.RegisterHooks(this.hooks);
    }

    internal void ObserveEpoch(int epoch)
    {
        if (!this.disposed && this.Commands.ObserveEpoch(epoch))
        {
            this.AdvanceHeroGeneration();
            this.combatAtlases.Clear();
        }
    }

    internal void OnHeroInitialized(Hero hero)
    {
        if (!this.disposed && ReferenceEquals(hero, GuestGameSession.Game?.hero))
        {
            this.OnLevelEntered(hero);
        }
    }

    internal bool IsLocalHero(Hero hero) => ReferenceEquals(hero, this.LocalHero);

    internal int ObserveLevel(Hero hero)
    {
        if (this.IsLocalHero(hero) && !ReferenceEquals(this.localLevel, hero._level))
        {
            this.OnLevelEntered(hero);
        }
        return this.generation;
    }

    internal void OnLevelEntered(Hero? hero)
    {
        this.LocalHero = hero;
        this.localLevel = hero?._level;
        this.Commands.DiscardPending();
        this.AdvanceHeroGeneration();
    }

    private void AdvanceHeroGeneration()
    {
        this.generation++;
        this.combatVisuals.Clear();
        this.ClearMobReports();
        this.preparing.Clear();
        this.shields.Clear();
    }

    private bool Hook_OldSkill_prepare(Hook_OldSkill.orig_prepare orig, OldSkill skill, int? data)
    {
        if (skill.owner is not Hero hero || !this.CanRecord(hero) || !IsEquipmentSkill(hero, skill))
        {
            return orig(skill, data);
        }

        this.ObserveLevel(hero);
        if (this.preparing.ContainsKey(skill))
        {
            return orig(skill, data);
        }
        var active = this.activeKillAction;
        var action = active != null && ReferenceEquals(this.FindKillAction(skill), active)
            ? active : new KillAction(++this.nextActionId, this.generation);
        var id = action.Id;
        this.preparing.Add(skill, id);
        this.killActions.AddOrUpdate(skill, action);
        var accepted = false;
        try
        {
            accepted = orig(skill, data);
            return accepted;
        }
        finally
        {
            if (!accepted && this.preparing.GetValueOrDefault(skill) == id)
            {
                this.preparing.Remove(skill);
                this.killActions.Remove(skill);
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
            if (item != null && ReferenceEquals(hero.activeSkillsManager.getOldSkill(item), skill))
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
        if (before > 0 && skill.chargeF <= 0 && skill.owner is Hero hero && this.CanRecord(hero)
            && this.preparing.Remove(skill, out var id))
        {
            this.RecordCommand(hero, new HeroActionCancelledData(), id);
        }
    }

    private void Hook_OldSkill_onDispose(Hook_OldSkill.orig_onDispose orig, OldSkill self)
    {
        this.preparing.Remove(self);
        this.killActions.Remove(self);
        orig(self);
    }

    private KillAction MarkReleased(OldSkill? skill)
    {
        var id = skill != null && this.preparing.Remove(skill, out var prepared) ? prepared : ++this.nextActionId;
        var action = new KillAction(id, this.generation);
        if (skill != null)
        {
            this.killActions.AddOrUpdate(skill, action);
        }
        return action;
    }

    private void Hook_HeroActiveSkillsManager_onActiveSkill(Hook_HeroActiveSkillsManager.orig_onActiveSkill orig,
        HeroActiveSkillsManager self, int id, double ratio)
    {
        var hero = self.hero;
        var item = hero != null && this.CanRecord(hero) && id is >= 0 and <= 1 ? hero.inventory.getActiveOn(id) : null;
        if (hero == null || item == null)
        {
            orig(self, id, ratio);
            return;
        }

        var generation = this.ObserveLevel(hero);
        var permanentId = item.permanentId;
        var action = this.MarkReleased(self.getOldSkill(item));
        var pose = HeroSyncNative.CaptureExecutionState(hero);
        var requiredLoadout = item.hasTag("SingleUse".AsHaxeString()) || item.hasTag("TransformOnUse".AsHaxeString())
            ? HeroUtils.CollectLoadout(hero) : null;
        this.WithWeaponEffectOwner(hero, () => orig(self, id, ratio), action);
        if (generation == this.generation && ReferenceEquals(this.localLevel, hero._level))
        {
            _ = this.RecordCommand(hero, new SkillUseData { Slot = id, ItemPermanentId = permanentId },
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
        var item = hero != null && this.CanRecord(hero) ? weapon.item : null;
        var slot = item?.posID ?? -1;
        if (hero == null || item == null || slot is < 0 or > 1)
        {
            orig(self, weapon);
            return;
        }

        var generation = this.ObserveLevel(hero);
        var cycle = weapon.get_cycle();
        var permanentId = item.permanentId;
        var action = this.MarkReleased(weapon.get_curSkill());
        var pose = HeroSyncNative.CaptureExecutionState(hero);
        this.WithWeaponEffectOwner(hero, () => orig(self, weapon), action);
        if (generation == this.generation && ReferenceEquals(this.localLevel, hero._level))
        {
            _ = this.RecordCommand(hero, new WeaponExecuteData { Slot = slot, ItemPermanentId = permanentId, Cycle = cycle },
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
        if (hero == null || !this.IsLocalHero(hero)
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
        var generation = this.ObserveLevel(hero);
        var action = this.MarkReleased(self.get_curSkill());
        var pose = HeroSyncNative.CaptureExecutionState(hero);
        var world = this.session.ClientWorld;
        var level = hero._level;
        var previous = this.releasingBow;
        this.releasingBow = self;
        try
        {
            this.WithWeaponEffectOwner(hero, () => orig(self), action);
        }
        finally
        {
            this.releasingBow = previous;
        }
        if (generation == this.generation && ReferenceEquals(world, this.session.ClientWorld)
            && ReferenceEquals(level, hero._level))
        {
            _ = this.RecordCommand(hero, data, action.Id, pose);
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
        var hero = this.LocalHero;
        if (this.disposed || !this.session.CanRecordActions || shield == null || shield.destroyed
            || hero == null || !ReferenceEquals(shield.owner, hero)
            || shield.item == null || shield.item.posID is < 0 or > 1)
        {
            return;
        }
        if (!this.shields.TryGetValue(shield, out var state))
        {
            this.shields.Add(shield, state = new ShieldState());
        }
        if ((phase == ShieldIntentKind.HoldStart && state.Holding)
            || (phase == ShieldIntentKind.ParryStart && state.Parrying)
            || (phase == ShieldIntentKind.ParryEnd && !state.Parrying))
        {
            return;
        }
        if (!this.RecordCommand(hero, new ShieldControlData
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

    internal bool RecordCommand<TData>(Hero hero, TData data, long actionId = 0, HeroExecutionState? pose = null,
        PlayerLoadout? requiredLoadout = null) where TData : class
        => this.RecordCommand(hero, data, out _, actionId, pose, requiredLoadout);

    internal bool RecordCommand<TData>(Hero hero, TData data, out long commandId, long actionId = 0,
        HeroExecutionState? pose = null, PlayerLoadout? requiredLoadout = null) where TData : class
    {
        commandId = 0;
        var world = this.session.ClientWorld;
        if (!this.CanRecord(hero) || world == null || world.Epoch < 0)
        {
            return false;
        }
        var epoch = world.Epoch;
        var current = this.ObserveLevel(hero);
        var level = hero._level;
        var key = LevelUtils.KeyOfActiveLevel(GuestGameSession.Game, level);
        // Native state reads can re-enter game code. Do not publish into a replaced world/hero.
        if (!key.IsValid || !this.CanRecord(hero) || this.generation != current || !ReferenceEquals(level, hero._level)
            || !ReferenceEquals(world, this.session.ClientWorld) || world.Epoch != epoch)
        {
            return false;
        }
        var (typeId, payload) = HeroMessageProtocol.Codec.Encode(data, HeroMessageDirection.ClientToServer);
        var command = new HeroCommandMessage
        {
            Epoch = epoch,
            CommandId = this.Commands.NextCommandId(),
            TypeId = typeId,
            Payload = payload,
            ClientTimeMs = this.session.SyncedTimeMs,
            LevelId = key.LevelId,
            SubLevelIndex = key.SubLevelIndex,
            ActionId = actionId,
            HeroGeneration = current,
            ReleasePose = pose,
        };
        if (this.Commands.TryEnqueue(command, requiredLoadout))
        {
            commandId = command.CommandId;
            return true;
        }
        Logger.Warning("Hero command queue unavailable: epoch={Epoch} type={TypeId} pending={Pending}",
            epoch, typeId, this.Commands.PendingCount);
        return false;
    }

    private bool CanRecord(Hero hero) => !this.disposed && this.session.CanRecordActions
        && !hero.destroyed && this.IsLocalHero(hero);

    private bool OwnsTarget(Entity target)
    {
        var world = this.session.ClientWorld;
        return world == null || ((target is not Hero || this.IsLocalHero((Hero)target))
            && (target is not Mob mob || !world.IsReplicatedMob(mob)));
    }

    private bool OwnsAttack(AttackData attack)
        => (attack.source is Hero hero && this.IsLocalHero(hero))
            || (attack.sourceWeapon?.owner is Hero weaponOwner && this.IsLocalHero(weaponOwner))
            || (attack.source is not (Mob or Hero) && (this.OwnsEmitterAttack(attack.source)
                || this.OwnsEmitterAttack(attack.carrier)));

    private bool OwnsEmitterAttack(Entity? entity)
        => entity is Bullet or Grenade or AnathemaProjectile or Active && this.FindParticleEmitterOwner(entity) != null;

    private void ObserveHit(Hook__AttackUtils.orig_hit orig, AttackData attack, Entity target)
    {
        var world = this.session.ClientWorld;
        var action = this.FindMobAttack(attack);
        if (target is not Hero hero || world == null || action == null || !this.IsLocalHero(hero)
            || world.Epoch != action.Epoch)
        {
            var owner = this.FindParticleAttackOwner(attack);
            var killAction = owner == null ? null : this.FindHitKillAction(attack);
            var targetMob = target as Mob;
            var mobNetId = owner != null && world != null && targetMob is { destroyed: false, life: > 0 }
                && world.TryGetMobForKillReport(targetMob, out var id) ? id : 0;
            if (mobNetId != 0 && killAction != null)
            {
                this.mobHitActions.AddOrUpdate(attack, killAction);
            }
            if (owner != null || this.weaponEffectOwner != null)
            {
                this.WithWeaponEffectOwner(owner, () => orig(attack, target), killAction);
            }
            else
            {
                orig(attack, target);
            }
            if (mobNetId != 0 && world != null && owner != null && targetMob != null)
            {
                this.ReportMobKill(world, owner, targetMob, mobNetId, killAction);
            }
            return;
        }

        var previous = this.observedAttack;
        var previousShield = this.shieldResult;
        OldMobSkill? nativeSkill = null;
        if (world.TryGetRemoteMob(action.NetId, out var source))
        {
            nativeSkill = NativeMobSkill.Find(source, action.SkillId);
        }
        var charging = nativeSkill?.chargeF > 0;
        this.observedAttack = attack;
        this.shieldResult = null;
        MobAttackResultKind result;
        try
        {
            orig(attack, hero);
            result = this.shieldResult ?? (attack.hitResult?.Index switch
            {
                HitResult.Indexes.Miss => MobAttackResultKind.Miss,
                HitResult.Indexes.Block => MobAttackResultKind.Blocked,
                _ => MobAttackResultKind.Hit,
            });
        }
        finally
        {
            this.observedAttack = previous;
            this.shieldResult = previousShield;
        }

        if (ReferenceEquals(world, this.session.ClientWorld) && world.Epoch == action.Epoch)
        {
            var index = this.hitIndices.GetValue(action, static _ => new StrongBox<int>());
            this.RecordCommand(hero, new MobAttackResultData
            {
                MobNetId = action.NetId,
                MobActionId = action.ActionId,
                HitIndex = ++index.Value,
                Result = result,
                SkillInterrupted = result == MobAttackResultKind.Parried && charging
                    && nativeSkill != null && !nativeSkill.destroyed && nativeSkill.chargeF <= 0,
            });
        }
    }

    private MobModifierEvent? FindMobAttack(AttackData attack)
    {
        if (attack.carrier is Entity carrier && this.projectileActions.TryGetValue(carrier, out var origin))
        {
            return origin;
        }
        if (attack.source is Entity source && this.projectileActions.TryGetValue(source, out origin))
        {
            return origin;
        }

        return this.executingMob != null && (ReferenceEquals(this.executingMob, attack.source)
            || (attack.source == null && attack.carrier == null)) ? this.executingAction : null;
    }

    private void Hook_OldMobSkill_execute(Hook_OldMobSkill.orig_execute orig, OldMobSkill skill, double? ratio)
    {
        if (skill.owner is not Mob mob || this.session.ClientWorld == null
            || !this.session.ClientWorld.TryGetMobAttack(mob, skill, out var action))
        {
            orig(skill, ratio);
            return;
        }

        var previousAction = this.executingAction;
        var previousMob = this.executingMob;
        this.executingAction = action;
        this.executingMob = mob;
        try
        {
            orig(skill, ratio);
        }
        finally
        {
            this.executingAction = previousAction;
            this.executingMob = previousMob;
        }
    }

    private void Hook_Entity_init(Hook_Entity.orig_init orig, Entity entity)
    {
        if (this.executingAction != null && entity is Bullet or Grenade)
        {
            this.projectileActions.AddOrUpdate(entity, this.executingAction);
        }
        else
        {
            this.TrackWeaponEffectEmitter(entity);
        }
        orig(entity);
    }

    private void Hook_BaseShield_onShieldBlock(Hook_BaseShield.orig_onShieldBlock orig,
        BaseShield shield, AttackData attack, bool fullParry)
    {
        orig(shield, attack, fullParry);
        if (ReferenceEquals(this.observedAttack, attack) && this.IsLocalHero(shield.owner))
        {
            this.shieldResult = fullParry ? MobAttackResultKind.Parried : MobAttackResultKind.Blocked;
        }
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }
        this.disposed = true;
        this.generation++;
        this.hooks.Dispose();
        this.particleEmitters.Clear();
        this.killActions.Clear();
        this.mobHitActions.Clear();
        this.combatVisuals.Clear();
        this.combatSpriteIds.Clear();
        this.combatAtlases.Clear();
        this.Commands.Clear();
        this.ClearMobReports();
        this.shields.Clear();
        this.preparing.Clear();
    }
}
