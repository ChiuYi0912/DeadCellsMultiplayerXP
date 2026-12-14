namespace DeadCellsMultiplayerX.Server.World.Mobs;

using dc;
using dc.en;
using dc.en.mob.boss;
using dc.pr;
using dc.tool.skill;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.EntityEvents;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.MobBehavior;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using DeadCellsMultiplayerX.Server.Integration.Events;
using DeadCellsMultiplayerX.Server.World.Actors;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Mobs.Behavior;
using DeadCellsMultiplayerX.Server.World.Mobs.Combat;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using DeadCellsMultiplayerX.Server.World.Replication.Frames;
using HaxeProxy.Runtime;
using ModCore.Events;

internal sealed class ServerMobRuntime : ServerActorComponent, IServerEntityEventSource
{
    private readonly Func<int> getEpoch;
    private readonly ServerEntityRegistry entities;
    private readonly ServerMobEventOutbox events;
    private readonly ServerMobAttackRouter attacks;
    private readonly MobTargeting aggro;
    private readonly Func<long> clock;
    private readonly HookGroup hooks = new();

    public ServerMobRuntime(ServerEntityRegistry entities, Func<int> getEpoch, Func<long> clock,
        ServerHeroRoster heroes, MobTargeting aggro)
    {
        this.entities = entities;
        this.aggro = aggro;
        this.clock = clock;
        this.events = new ServerMobEventOutbox();
        this.attacks = new ServerMobAttackRouter(events: this.events);
        this.InfectionRespawner = new ServerMobInfectionRespawner(entities, heroes, clock, this.RemoveMob);
        this.getEpoch = getEpoch;
        this.RegisterNativeEvents(this.hooks);
        this.InfectionRespawner.RegisterHooks(this.hooks);
        this.hooks.Add(new ServerMobDeath(entities, aggro));
    }

    internal ServerMobInfectionRespawner InfectionRespawner { get; }

    private void RemoveMob(Mob mob, EntityDespawnReason reason)
    {
        this.aggro.ForgetMob(mob);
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
            var tryGetMobAndNotDestroyed = this.entities.TryGetMob(action.NetId, out var source) && !source.destroyed;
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

    protected override void OnTick(long nowMs) => this.attacks.ExpireResults(nowMs);

    protected override void OnBeginEpoch(int epoch) => this.Clear();

    protected override void MyDispose()
    {
        this.hooks.Dispose();
        this.Clear();
    }

    IReadOnlyList<EntityEvent> IServerEntityEventSource.PeekEntityEvents() => this.events.Peek();

    void IServerEntityEventSource.CommitEntityEvents(int count) => this.events.Commit(count);

    private void Clear()
    {
        this.InfectionRespawner.Clear();
        this.events.Clear();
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
            if (!this.aggro.TryGetTargetHero(mob, target, out var combatant))
            {
                return;
            }
            targetGuid = combatant.OwnerGuid;
        }

        this.attacks.SubmitSkill(new MobModifierEvent
        {
            Epoch = this.getEpoch(),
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
            this.aggro.ForgetImpale(skill);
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
        new BossTargeting(this.aggro).RegisterHooks(group);
    }

    private Mob? Hook__Mob_create(Hook__Mob.orig_create orig, String k, Level level, int cx, int cy,
        int dmgTier, Ref<int> lifeTier)
    {
        var mob = orig(k, level, cx, cy, dmgTier, lifeTier);
        if (mob != null && !this.IsDisposed)
        {
            this.entities.Register(mob, null, level);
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
            this.entities.Register(mob, descriptor, self);
            if (!this.IsDisposed)
            {
                EventSystem.BroadcastEvent<IOnAttachMob, IOnAttachMob.Data>(new(descriptor, mob));
            }
        }
        return mob;
    }

    private void Hook_Mob_preUpdate(Hook_Mob.orig_preUpdate orig, Mob self)
        => this.aggro.RunAsMobHero(self, () => orig(self));

    private void Hook_Mob_fixedUpdate(Hook_Mob.orig_fixedUpdate orig, Mob self)
        => this.aggro.RunMobWithViewport(self, () => orig(self));

    private void Hook_Mob_postUpdate(Hook_Mob.orig_postUpdate orig, Mob self)
        => this.aggro.RunAsMobHero(self, () => orig(self));

    private bool Hook_OldSkill_prepare(Hook_OldSkill.orig_prepare orig, OldSkill self, int? data)
    {
        if (self is not OldMobSkill skill || skill.owner is not Mob owner)
        {
            return orig(self, data);
        }

        return owner is MamaTick mamaTick && BossTargeting.IsMamaTickImpale(mamaTick, skill)
            ? this.aggro.PrepareImpale(owner, skill, Prepare)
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
        var shouldUpdateImpale = self.owner is MamaTick mamaTick && BossTargeting.IsMamaTickImpale(mamaTick, self);
        if (shouldUpdateImpale)
        {
            this.aggro.UpdateImpale(self, () => orig(self));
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
