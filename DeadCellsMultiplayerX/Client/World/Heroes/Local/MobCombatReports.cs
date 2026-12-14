namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

using System.Runtime.CompilerServices;
using dc;
using dc.en;
using dc.tool.atk;
using dc.tool.skill;
using dc.tool.weap;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.World;
using DeadCellsMultiplayerX.Client.World.Mobs.Replication;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.MobBehavior;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Heroes;
using DeadCellsMultiplayerX.Gameplay.Mobs;

internal sealed class MobCombatReports(
    LocalHeroActionRecorder actions, HeroAttackOrigins origins, GuestGameSession session) : IOnHeroGenerationChanged
{
    private AttackData? observedAttack;
    private MobAttackResultKind? shieldResult;
    private MobModifierEvent? executingAction;
    private Mob? executingMob;
    private readonly ConditionalWeakTable<Entity, MobModifierEvent> projectileActions = [];
    private readonly ConditionalWeakTable<MobModifierEvent, StrongBox<int>> hitIndices = [];

    private readonly ConditionalWeakTable<AttackData, HeroAttack> mobHitActions = [];
    private readonly Queue<(uint NetId, long ActionId)> pendingMobKills = [];
    private readonly Queue<PendingMobDamage> pendingMobDamage = [];
    private MobDamageCapture? activeMobDamage;

    private sealed class MobDamageCapture(Mob mob, MobDamageCapture? parent)
    {
        public Mob Mob { get; } = mob;
        public MobDamageCapture? Parent { get; } = parent;
        public long NestedLifeLoss { get; set; }
    }

    internal void RegisterHooks(HookGroup group)
    {
        group.Listen(this);
        group.Subscribe(() => Hook_Mob.onDie += this.Hook_Mob_onDie,
            () => Hook_Mob.onDie -= this.Hook_Mob_onDie);
        group.Subscribe(() => Hook_Entity.applyAttackResult += this.Hook_Entity_applyAttackResult,
            () => Hook_Entity.applyAttackResult -= this.Hook_Entity_applyAttackResult);
        new AttackOwnership(this.OwnsTarget, this.ObserveHit, origins.OwnsAttack).RegisterHooks(group);
        group.Subscribe(
            () => Hook_BaseShield.onShieldBlock += this.Hook_BaseShield_onShieldBlock,
            () => Hook_BaseShield.onShieldBlock -= this.Hook_BaseShield_onShieldBlock);
        group.Subscribe(() => Hook_OldMobSkill.execute += this.Hook_OldMobSkill_execute,
            () => Hook_OldMobSkill.execute -= this.Hook_OldMobSkill_execute);
        group.Subscribe(() => Hook_Entity.init += this.Hook_Entity_init,
            () => Hook_Entity.init -= this.Hook_Entity_init);
    }

    private bool OwnsTarget(Entity target)
    {
        var world = session.ClientWorld;
        return world == null || ((target is not Hero || actions.IsLocalHero((Hero)target))
            && (target is not Mob mob || !world.IsReplicatedMob(mob)));
    }

    private void ObserveHit(Hook__AttackUtils.orig_hit orig, AttackData attack, Entity target)
    {
        var world = session.ClientWorld;
        var action = this.FindMobAttack(attack);
        if (target is not Hero hero || world == null || action == null || !actions.IsLocalHero(hero)
            || world.Epoch != action.Epoch)
        {
            var owner = origins.AttackOwner(attack);
            var killAction = owner == null ? null : origins.FromHit(attack);
            var targetMob = target as Mob;
            var mobNetId = owner != null && world != null && targetMob is { destroyed: false, life: > 0 }
                && world.TryGetMobForKillReport(targetMob, out var id) ? id : 0;
            var mobNetIdIsNonzero = mobNetId != 0;
            if (mobNetIdIsNonzero && killAction != null)
            {
                this.mobHitActions.AddOrUpdate(attack, killAction);
            }
            var hasOwner = owner != null || origins.Owner != null;
            if (hasOwner)
            {
                origins.RunAs(owner, () => orig(attack, target), killAction);
            }
            else
            {
                orig(attack, target);
            }
            var mobNetIdIsNonzeroNow = mobNetId != 0;
            if (mobNetIdIsNonzeroNow && world != null && owner != null && targetMob != null)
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
            nativeSkill = MobSkills.Find(source, action.SkillId);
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

        var isAttackWorldStillCurrent = ReferenceEquals(world, session.ClientWorld) && world.Epoch == action.Epoch;
        if (isAttackWorldStillCurrent)
        {
            var index = this.hitIndices.GetValue(action, static _ => new StrongBox<int>());
            actions.RecordCommand(hero, new MobAttackResultData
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
        if (skill.owner is not Mob mob || session.ClientWorld == null
            || !session.ClientWorld.TryGetMobAttack(mob, skill, out var action))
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
            origins.TrackEmitter(entity);
        }
        orig(entity);
    }

    private void Hook_BaseShield_onShieldBlock(Hook_BaseShield.orig_onShieldBlock orig,
        BaseShield shield, AttackData attack, bool fullParry)
    {
        orig(shield, attack, fullParry);
        var observedAttackMatchesAttackAndIsLocalHero = ReferenceEquals(this.observedAttack, attack) && actions.IsLocalHero(shield.owner);
        if (observedAttackMatchesAttackAndIsLocalHero)
        {
            this.shieldResult = fullParry ? MobAttackResultKind.Parried : MobAttackResultKind.Blocked;
        }
    }

    private void Hook_Mob_onDie(Hook_Mob.orig_onDie orig, Mob mob)
    {
        var world = session.ClientWorld;
        var attack = mob.lastAtkData;
        var owner = attack == null ? null : origins.AttackOwner(attack);
        HeroAttack? action = null;
        var hasEffectOwner = owner != null;
        if (hasEffectOwner && attack != null && !this.mobHitActions.TryGetValue(attack, out action))
        {
            action = origins.FromEmitter(attack.carrier) ?? origins.FromEmitter(attack.source);
        }
        if (owner == null || world == null || !world.TryGetMobForKillReport(mob, out var netId))
        {
            orig(mob);
            return;
        }

        var actionGenerationMatchesActionsGeneration = action?.Generation == actions.Generation;
        if (actionGenerationMatchesActionsGeneration)
        {
            origins.RunAs(owner, () => orig(mob), action);
        }
        else
        {
            orig(mob);
        }

        this.ReportMobKill(world, owner, mob, netId, action);
    }

    private void ReportMobKill(ClientWorld world, Hero hero, Mob mob, uint netId, HeroAttack? action)
    {
        var cannotReportMobKill = !mob.onDieDone
            || !ReferenceEquals(world, session.ClientWorld) || !world.RecordLocalMobDeath(mob, netId);
        if (cannotReportMobKill)
        {
            return;
        }

        var generation = actions.ObserveLevel(hero);
        var actionId = action?.Generation == generation ? action.Id : 0;
        this.pendingMobKills.Enqueue((netId, actionId));
    }

    private void Hook_Entity_applyAttackResult(Hook_Entity.orig_applyAttackResult orig, Entity target, AttackData hit)
    {
        if (target is not Mob mob)
        {
            orig(target, hit);
            return;
        }

        var ancestor = this.activeMobDamage;
        while (ancestor != null && !ReferenceEquals(ancestor.Mob, mob))
        {
            ancestor = ancestor.Parent;
        }
        var world = session.ClientWorld;
        var action = MobDamage.IsDirectHeroAttack(mob, hit) && hit.source is Hero hero && actions.CanRecord(hero)
            ? origins.FromHit(hit) : null;
        var netId = action != null && world != null && mob.life > 0
            && world.TryGetMobForKillReport(mob, out var id) ? id : 0;
        var ancestorIsMissingAndNetIdIsZero = ancestor == null && netId == 0;
        if (ancestorIsMissingAndNetIdIsZero)
        {
            orig(target, hit);
            return;
        }

        var previousLife = System.Math.Max(0, mob.life);
        var uncappedDamage = netId != 0 && MobDamage.HasUncappedHitDamage(mob) ? hit.finalDmg : 0;
        var previousCapture = this.activeMobDamage;
        var capture = new MobDamageCapture(mob, previousCapture);
        this.activeMobDamage = capture;
        try
        {
            orig(target, hit);
        }
        finally
        {
            this.activeMobDamage = previousCapture;
        }

        var lifeLoss = previousLife - (long)System.Math.Max(0, mob.life);
        if (ancestor != null)
        {
            ancestor.NestedLifeLoss += lifeLoss;
        }
        // Damage callbacks can cause another hit on the same Mob before this call returns.
        var damage = lifeLoss - capture.NestedLifeLoss;
        var netIdIsZeroNow = netId == 0;
        if (netIdIsZeroNow || world == null || action?.Generation != actions.Generation || damage <= 0
            || !ReferenceEquals(world, session.ClientWorld))
        {
            return;
        }

        var lifeLost = (int)System.Math.Min(damage, previousLife);
        var reportedDamage = mob.onDieDone && lifeLost == previousLife && uncappedDamage > lifeLost
            ? MobDamage.GetLethalDamage(lifeLost, uncappedDamage, hit.inflictedDmg)
            : lifeLost;
        var pending = new PendingMobDamage(
            new MobDamageReportData(netId, reportedDamage,
                hit.hitResult is HitResult.Critical, hit.dmgType is DamageType.PhysicalAffect),
            action.Id);
        world.PredictMobDamage(pending);
        this.pendingMobDamage.Enqueue(pending);
    }

    internal void FlushMobReports(int batchSize)
    {
        var hasNoMobReports = this.pendingMobDamage.Count == 0 && this.pendingMobKills.Count == 0;
        if (hasNoMobReports)
        {
            return;
        }
        var hero = actions.LocalHero;
        if (hero == null || !actions.CanRecord(hero))
        {
            return;
        }

        // A generation change clears both queues and their pending health predictions.
        actions.ObserveLevel(hero);
        while (actions.Commands.PendingCount < batchSize && this.pendingMobDamage.TryPeek(out var damage))
        {
            if (!actions.RecordCommand(hero, damage.Report, out var commandId, damage.ActionId))
            {
                break;
            }
            damage.CommandId = commandId;
            this.pendingMobDamage.TryDequeue(out _);
        }
        while (actions.Commands.PendingCount < batchSize && this.pendingMobKills.TryPeek(out var kill))
        {
            if (!actions.RecordCommand(hero, new MobKillReportData(kill.NetId), kill.ActionId))
            {
                break;
            }
            this.pendingMobKills.TryDequeue(out _);
        }
    }

    void IOnHeroGenerationChanged.OnHeroGenerationChanged(IOnHeroGenerationChanged.Change change)
    {
        var sourceDiffersFromActions = change.Source != actions;
        if (sourceDiffersFromActions)
        {
            return;
        }
        this.pendingMobKills.Clear();
        this.pendingMobDamage.Clear();
        session.ClientWorld?.ClearMobDamagePredictions();
    }
}
