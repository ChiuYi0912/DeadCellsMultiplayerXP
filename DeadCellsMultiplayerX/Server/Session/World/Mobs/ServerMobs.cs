namespace DeadCellsMultiplayerX.Server.Session.World.Mobs;

using System.Runtime.CompilerServices;
using dc;
using dc.en;
using dc.en.mob.boss;
using dc.pr;
using dc.tool.skill;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.MobBehavior;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using DeadCellsMultiplayerX.Server.Events;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Server.Session.World.Heroes;
using DeadCellsMultiplayerX.Server.Session.World.Mobs.Combat;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Entities;
using HaxeProxy.Runtime;
using ModCore.Events;

internal sealed class ServerMobs : ScopedEventReceiver, IOnMobDying, IOnMobDied
{
    private readonly int epoch;
    private readonly ConditionalWeakTable<Mob, object> suppressed = [];
    private static readonly object NoDrops = new();
    internal ServerMobThreat Threat { get; }
    internal MobTargeting Targeting { get; }
    internal ServerMobReplication Replication { get; }
    internal ServerMobEventOutbox Events { get; } = new();
    private readonly ServerEntityRegistry entities;
    private readonly ServerMobAttackRouter attacks;
    private readonly Func<long> clock;
    private readonly HookGroup hooks = new();

    internal ServerMobs(ServerEntityRegistry entities, int epoch, Func<long> clock, ServerHeroRoster heroes)
    {
        this.entities = entities;
        this.epoch = epoch;
        this.clock = clock;
        this.Replication = new(clock);
        this.Threat = new(heroes, entities, clock);
        this.Targeting = new(heroes, this.Threat, epoch);
        this.attacks = new(this.Events);
        this.RegisterNativeEvents(this.hooks);
        this.InfectionRespawner = new(heroes, clock, this);
    }

    internal uint Register(Mob mob, dc.level.Mob? descriptor, Level level)
        => this.entities.Register(EntityKind.Mob, mob, descriptor, level);

    internal bool TryGet(uint netId, out Mob mob)
    {
        if (this.entities.TryGet(netId, out var entry) && entry.Native is Mob native)
        {
            mob = native;
            return true;
        }

        mob = null!;
        return false;
    }

    internal void SuppressDrops(Mob mob) => this.suppressed.TryAdd(mob, NoDrops);

    internal bool DropsSuppressed(Mob mob) => this.suppressed.TryGetValue(mob, out _);

    void IOnMobDying.OnMobDying(MobDeathContext death)
    {
        death.UseHeroContext(this.Targeting.ResolveMobHeroContext(death.Mob));
        if (this.DropsSuppressed(death.Mob))
        {
            death.DiscardQueuedDrops();
        }
        else
        {
            death.SpawnQueuedDrops();
        }
    }

    void IOnMobDied.OnMobDied(Mob mob) => this.RemoveMob(mob, EntityDespawnReason.Killed);

    internal ServerMobInfectionRespawner InfectionRespawner { get; }

    internal void RemoveMob(Mob mob, EntityDespawnReason reason)
    {
        this.Targeting.ForgetMob(mob);
        if (this.entities.TryGetNetId(mob, out var netId))
        {
            this.attacks.Remove(netId);
        }
        this.entities.Remove(mob, reason);
    }

    internal bool RecordAttackResult(ServerHero actor, MobAttackResultData result)
    {
        var now = this.clock();
        if (this.IsDisposed || !this.attacks.TryRecordResult(actor.OwnerGuid, actor.LevelKey, result, now, out var action))
        {
            return false;
        }

        if (result.SkillInterrupted && this.attacks.IsCurrent(action))
        {
            var tryGetMobAndNotDestroyed = this.TryGet(action.NetId, out var source) && !source.destroyed;
            if (tryGetMobAndNotDestroyed)
            {
                var skill = MobSkills.Find(source, action.SkillId);
                if (skill != null)
                {
                    var chargeFIsPositive = skill.chargeF > 0;
                    if (chargeFIsPositive)
                    {
                        skill.interrupt();
                    }
                }
            }
        }
        return true;
    }

    internal void Tick(long nowMs) => this.attacks.ExpireResults(nowMs);

    protected override void OnDispose()
    {
        this.InfectionRespawner.Dispose();
        this.hooks.Dispose();
        this.Targeting.Dispose();
        this.Threat.Dispose();
        this.Replication.Dispose();
        this.Events.Clear();
        this.attacks.Clear();
    }

    private void RecordSkillStart(
        Mob mob, OldMobSkill skill, Entity? target, int? data)
    {
        if (this.IsDisposed || mob.destroyed || mob.life <= 0 || skill.destroyed || !this.entities.TryGetNetId(mob, out var netId))
        {
            return;
        }

        var level = GameLevels.KeyOf(mob._level);
        if (!level.IsValid)
        {
            return;
        }

        var targetGuid = string.Empty;
        var hasTarget = target != null;
        if (hasTarget)
        {
            if (!this.Targeting.TryGetTargetHero(mob, target, out var combatant))
            {
                return;
            }
            targetGuid = combatant.OwnerGuid;
        }

        this.attacks.SubmitSkill(new MobModifierEvent
        {
            Epoch = this.epoch,
            NetId = netId,
            EntityKind = EntityKind.Mob,
            Kind = MobModifierEventKind.ActionStarted,
            SkillId = skill.id.ToString(),
            TargetGuid = targetGuid,
            SkillRatio = data,
            ServerTimeMs = this.clock(),
            LevelId = level.LevelId,
            SubLevelIndex = level.SubLevelIndex,
        });
    }

    private void OnSkillInterrupted(Mob mob, OldMobSkill skill)
    {
        var mobNow = mob is MamaTick;
        if (mobNow)
        {
            this.Targeting.ForgetImpale(skill);
        }
        if (!this.IsDisposed && this.entities.TryGetNetId(mob, out var id))
        {
            this.attacks.End(id, skill.id.ToString(), this.clock());
        }
    }

    private void RegisterNativeEvents(HookGroup group)
    {
        group.Subscribe(
            () => Hook_Level.attachMob += this.Hook_Level_attachMob,
            () => Hook_Level.attachMob -= this.Hook_Level_attachMob);
        group.Subscribe(
            () => Hook__Mob.create += this.Hook__Mob_create,
            () => Hook__Mob.create -= this.Hook__Mob_create);
        group.Subscribe(
            () => Hook_Mob.preUpdate += this.Hook_Mob_preUpdate,
            () => Hook_Mob.preUpdate -= this.Hook_Mob_preUpdate);
        group.Subscribe(
            () => Hook_Mob.fixedUpdate += this.Hook_Mob_fixedUpdate,
            () => Hook_Mob.fixedUpdate -= this.Hook_Mob_fixedUpdate);
        group.Subscribe(
            () => Hook_Mob.postUpdate += this.Hook_Mob_postUpdate,
            () => Hook_Mob.postUpdate -= this.Hook_Mob_postUpdate);
        group.Subscribe(
            () => Hook_OldSkill.prepare += this.Hook_OldSkill_prepare,
            () => Hook_OldSkill.prepare -= this.Hook_OldSkill_prepare);
        group.Subscribe(
            () => Hook_OldMobSkill.update += this.Hook_OldMobSkill_update,
            () => Hook_OldMobSkill.update -= this.Hook_OldMobSkill_update);
        group.Subscribe(
            () => Hook_OldMobSkill.execute += this.Hook_OldMobSkill_execute,
            () => Hook_OldMobSkill.execute -= this.Hook_OldMobSkill_execute);
        group.Subscribe(
            () => Hook_OldSkill.interrupt += this.Hook_OldSkill_interrupt,
            () => Hook_OldSkill.interrupt -= this.Hook_OldSkill_interrupt);
        group.Subscribe(
            () => Hook_Entity.dispose += this.Hook_Entity_dispose,
            () => Hook_Entity.dispose -= this.Hook_Entity_dispose);
    }

    private Mob? Hook__Mob_create(Hook__Mob.orig_create orig, String k, Level level, int cx, int cy,
        int dmgTier, Ref<int> lifeTier)
    {
        var mob = orig(k, level, cx, cy, dmgTier, lifeTier);
        if (mob != null && !this.IsDisposed)
        {
            this.Register(mob, null, level);
            if (!this.IsDisposed)
            {
                int? safeLifeTier = lifeTier.IsNull ? 0 : lifeTier.value;
                EventSystem.BroadcastEvent<IOnCreateMob, IOnCreateMob.Data>(
                    new(mob, k, cx, cy, dmgTier, safeLifeTier));
            }
        }
        return mob;
    }

    private Mob? Hook_Level_attachMob(Hook_Level.orig_attachMob orig, Level self, dc.level.Mob descriptor)
    {
        var mob = orig(self, descriptor);
        if (mob != null && !this.IsDisposed)
        {
            this.Register(mob, descriptor, self);
            if (!this.IsDisposed)
            {
                EventSystem.BroadcastEvent<IOnAttachMob, IOnAttachMob.Data>(new(descriptor, mob));
            }
        }
        return mob;
    }

    private void Hook_Mob_preUpdate(Hook_Mob.orig_preUpdate orig, Mob self)
        => this.Targeting.RunAsMobHero(self, () => orig(self));

    private void Hook_Mob_fixedUpdate(Hook_Mob.orig_fixedUpdate orig, Mob self)
        => this.Targeting.RunMobWithViewport(self, () => orig(self));

    private void Hook_Mob_postUpdate(Hook_Mob.orig_postUpdate orig, Mob self)
        => this.Targeting.RunAsMobHero(self, () => orig(self));

    private bool Hook_OldSkill_prepare(Hook_OldSkill.orig_prepare orig, OldSkill self, int? data)
    {
        if (self is not OldMobSkill skill || skill.owner is not Mob owner)
        {
            return orig(self, data);
        }

        return owner is MamaTick mamaTick && MobTargeting.IsMamaTickImpale(mamaTick, skill)
            ? this.Targeting.PrepareImpale(owner, skill, Prepare)
            : Prepare(null);

        bool Prepare(Entity? bossTarget)
        {
            var target = bossTarget ?? owner.aTarget;
            var prepared = orig(self, data);
            var isPreparedForOriginalOwner = prepared && self.owner?.HashlinkPointer == owner.HashlinkPointer;
            if (isPreparedForOriginalOwner)
            {
                this.RecordSkillStart(owner, skill, target, data);
            }
            return prepared;
        }
    }

    private void Hook_OldMobSkill_update(Hook_OldMobSkill.orig_update orig, OldMobSkill self)
    {
        var shouldUpdateImpale = self.owner is MamaTick mamaTick && MobTargeting.IsMamaTickImpale(mamaTick, self);
        if (shouldUpdateImpale)
        {
            this.Targeting.UpdateImpale(self, () => orig(self));
            return;
        }
        orig(self);
    }

    private void Hook_OldMobSkill_execute(Hook_OldMobSkill.orig_execute orig, OldMobSkill self, double? ratio)
    {
        var chargeMaxFIsNonpositive = self.chargeMaxF <= 0;
        if (chargeMaxFIsNonpositive && self.owner is Mob mob)
        {
            this.RecordSkillStart(mob, self, mob.aTarget, self.data);
        }
        orig(self, ratio);
    }

    private void Hook_OldSkill_interrupt(Hook_OldSkill.orig_interrupt orig, OldSkill self)
    {
        var charging = self.chargeF > 0;
        orig(self);
        if (charging && self is OldMobSkill skill && skill.owner is Mob mob)
        {
            var chargeFIsNonpositive = skill.chargeF <= 0;
            if (chargeFIsNonpositive)
            {
                this.OnSkillInterrupted(mob, skill);
            }
        }
    }

    private void Hook_Entity_dispose(Hook_Entity.orig_dispose orig, Entity self)
    {
        if (!this.IsDisposed && self is Mob mob)
        {
            this.RemoveMob(mob, EntityDespawnReason.Removed);
        }
        orig(self);
    }
}
