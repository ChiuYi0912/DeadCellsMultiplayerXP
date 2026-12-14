namespace DeadCellsMultiplayerX.Client.World.Mobs;

using dc.en;
using dc.tool.skill;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using ModCore.Events;

internal sealed class ReplicatedMobBehavior(GuestGameSession session) : ScopedEventReceiver, IOnMobDeathRequested
{
    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_Mob.aiLocked += this.LockReplicaAi,
            () => Hook_Mob.aiLocked -= this.LockReplicaAi);

        group.Subscribe(
            () => Hook_Mob.canUpdate += this.AllowReplicaUpdate,
            () => Hook_Mob.canUpdate -= this.AllowReplicaUpdate);

        group.Subscribe(
            () => Hook_Mob.moveBlocked += this.IsMovementBlocked,
            () => Hook_Mob.moveBlocked -= this.IsMovementBlocked);

        group.Subscribe(
            () => Hook_OldMobSkill.update += this.UpdateSkill,
            () => Hook_OldMobSkill.update -= this.UpdateSkill);

        group.Subscribe(
            () => Hook_OldSkill.isReady += this.IsSkillReady,
            () => Hook_OldSkill.isReady -= this.IsSkillReady);
        group.Subscribe(
            () => Hook_OldSkill.prepare += this.PrepareSkill,
            () => Hook_OldSkill.prepare -= this.PrepareSkill);
    }

    EventResult<bool> IOnMobDeathRequested.ShouldSuppressMobDeath(Mob mob)
        => session.ClientWorld?.IsDeathSuppressed(mob) == true ? new(true) : default;

    private bool AllowReplicaUpdate(Hook_Mob.orig_canUpdate orig, Mob self)
        => session.ClientWorld?.IsReplicatedMob(self) == true || orig(self);

    private bool LockReplicaAi(Hook_Mob.orig_aiLocked orig, Mob self)
        => session.ClientWorld?.IsReplicatedMob(self) == true || orig(self);

    private bool IsSkillReady(Hook_OldSkill.orig_isReady orig, OldSkill self)
        => (self is OldMobSkill skill && session.ClientWorld?.SkillReplay.IsPreparingFromServer(skill) == true) || orig(self);

    private bool PrepareSkill(Hook_OldSkill.orig_prepare orig, OldSkill self, int? data)
    {
        var shouldSkipPrepareSkill = self is OldMobSkill skill && skill.owner is Mob mob && session.ClientWorld?.IsReplicatedMob(mob) == true
            && session.ClientWorld?.SkillReplay.IsPreparingFromServer(skill) != true;
        if (shouldSkipPrepareSkill)
        {
            return false;
        }
        return orig(self, data);
    }

    private void UpdateSkill(Hook_OldMobSkill.orig_update orig, OldMobSkill self)
    {
        if (self.owner is not Mob mob || session.ClientWorld?.IsReplicatedMob(mob) != true)
        {
            orig(self);
            return;
        }

        // Native manual skills still update their charge and execute, but never select a new attack.
        var manual = self.manual;
        var allowInAir = self.allowInAir;
        var interruptOnNoTarget = self.interruptOnNoTarget;
        try
        {
            self.manual = true;
            if (session.ClientWorld.SkillReplay.RestoreAttackTarget(mob, self))
            {
                self.allowInAir = true;
                self.interruptOnNoTarget = false;
            }
            orig(self);
        }
        finally
        {
            self.manual = manual;
            self.allowInAir = allowInAir;
            self.interruptOnNoTarget = interruptOnNoTarget;
        }
    }

    private bool IsMovementBlocked(Hook_Mob.orig_moveBlocked orig, Mob self)
        => session.ClientWorld?.IsReplicatedMob(self) != true && orig(self);
}
