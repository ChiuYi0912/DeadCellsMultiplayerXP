namespace DeadCellsMultiplayerX.Server.World.Mobs.Hooks;

using dc;
using dc.en;
using dc.en.mob.boss;
using dc.pr;
using dc.tool.skill;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Server.Integration.Events;
using HaxeProxy.Runtime;
using ModCore.Events;

/// <summary>Mob 组件内部的 Hook 签名适配器，不经过 runtime 或查找全局世界。</summary>
internal sealed partial class ServerMobHooks(IServerMobHookHost host)
{
    private readonly IServerMobHookHost host = host;

    internal void RegisterHooks(HookGroup group)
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
            () => Hook_Mob.behaviourAi += this.Hook_Mob_behaviourAi,
            () => Hook_Mob.behaviourAi -= this.Hook_Mob_behaviourAi);
        group.Subscribe(
            () => Hook_Mob.aiLocked += this.Hook_Mob_aiLocked,
            () => Hook_Mob.aiLocked -= this.Hook_Mob_aiLocked);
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
        this.RegisterBossHooks(group);
    }
    private Mob Hook__Mob_create(Hook__Mob.orig_create orig, String k, Level level, int cx, int cy,
        int dmgTier, Ref<int> lifeTier)
    {
        var mob = orig(k, level, cx, cy, dmgTier, lifeTier);
        if (!this.host.IsDisposed)
        {
            this.host.RegisterMob(mob, null, level);
            this.host.TryAttach(mob);
            if (!this.host.IsDisposed)
            {
                int? safeLifeTier = lifeTier.IsNull ? 0 : lifeTier.value;
                EventSystem.BroadcastEvent<IOnCreateMob, IOnCreateMob.Data>(
                    new(mob, k, cx, cy, dmgTier, safeLifeTier));
            }
        }
        return mob;
    }

    private Mob Hook_Level_attachMob(Hook_Level.orig_attachMob orig, Level self, dc.level.Mob descriptor)
    {
        var mob = orig(self, descriptor);
        if (!this.host.IsDisposed)
        {
            this.host.RegisterMob(mob, descriptor, self);
            this.host.TryAttach(mob);
            if (!this.host.IsDisposed)
            {
                EventSystem.BroadcastEvent<IOnAttachMob, IOnAttachMob.Data>(new(descriptor, mob));
            }
        }
        return mob;
    }

    private void Hook_Mob_preUpdate(Hook_Mob.orig_preUpdate orig, Mob self)
        => this.host.OnPreUpdate(self, () => orig(self));

    private void Hook_Mob_fixedUpdate(Hook_Mob.orig_fixedUpdate orig, Mob self)
        => this.host.OnFixedUpdate(self, () => orig(self));

    private void Hook_Mob_postUpdate(Hook_Mob.orig_postUpdate orig, Mob self)
        => this.host.OnPostUpdate(self, () => orig(self));

    private void Hook_Mob_behaviourAi(Hook_Mob.orig_behaviourAi orig, Mob self)
    {
        if (!this.host.OnBehaviourAi(self))
        {
            orig(self);
        }
    }

    private bool Hook_Mob_aiLocked(Hook_Mob.orig_aiLocked orig, Mob self)
        => this.host.OnAiLocked(self, () => orig(self));

    private bool Hook_OldSkill_prepare(Hook_OldSkill.orig_prepare orig, OldSkill self, int? data)
    {
        if (self is not OldMobSkill skill || skill.owner is not Mob owner)
        {
            return orig(self, data);
        }

        return owner is MamaTick mamaTick && IsMamaTickImpale(mamaTick, skill)
            ? this.host.PrepareImpale(owner, skill, Prepare)
            : Prepare(null);

        bool Prepare(Entity? bossTarget)
        {
            var target = bossTarget ?? owner.aTarget;
            var prepared = orig(self, data);
            if (prepared && self.owner?.HashlinkPointer == owner.HashlinkPointer)
            {
                this.host.OnSkillPrepare(self, target, data);
            }
            return prepared;
        }
    }

    private void Hook_OldMobSkill_update(Hook_OldMobSkill.orig_update orig, OldMobSkill self)
    {
        if (self.owner is MamaTick mamaTick && IsMamaTickImpale(mamaTick, self))
        {
            this.host.UpdateImpale(self, () => orig(self));
            return;
        }
        orig(self);
    }

    private void Hook_OldMobSkill_execute(Hook_OldMobSkill.orig_execute orig, OldMobSkill self, double? ratio)
    {
        this.host.OnSkillExecute(self);
        orig(self, ratio);
    }

    private void Hook_OldSkill_interrupt(Hook_OldSkill.orig_interrupt orig, OldSkill self)
    {
        var charging = self.chargeF > 0;
        orig(self);
        if (charging && self is OldMobSkill skill && skill.owner is Mob mob && skill.chargeF <= 0)
        {
            this.host.OnSkillInterrupted(mob, skill);
        }
    }

    private void Hook_Entity_dispose(Hook_Entity.orig_dispose orig, Entity self)
    {
        if (!this.host.IsDisposed && self is Mob mob)
        {
            this.host.Detach(mob);
            this.host.UnregisterMob(mob);
        }
        orig(self);
    }
}
