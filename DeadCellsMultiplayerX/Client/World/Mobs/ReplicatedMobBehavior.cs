namespace DeadCellsMultiplayerX.Client.World.Mobs;

using dc;
using dc.en;
using dc.en.inter;
using dc.tool.skill;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Gameplay.Loot;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using ModCore.Events;
using NativePickup = dc.en.Loot;

internal sealed class ReplicatedMobBehavior : ScopedEventReceiver,
    IOnMobDeathRequested, IOnMobDying, IOnExtendedMobDropCapture
{
    private readonly GuestGameSession session;
    private readonly HookGroup hooks = new();
    private readonly DropCapture<Entity> drops = new(static entity => entity is NativePickup or ItemDrop);

    internal ReplicatedMobBehavior(GuestGameSession session)
    {
        this.session = session;
        this.hooks.Subscribe(
            () => Hook_Mob.aiLocked += this.LockReplicaAi,
            () => Hook_Mob.aiLocked -= this.LockReplicaAi);

        this.hooks.Subscribe(
            () => Hook_Mob.canUpdate += this.AllowReplicaUpdate,
            () => Hook_Mob.canUpdate -= this.AllowReplicaUpdate);

        this.hooks.Subscribe(
            () => Hook_Mob.moveBlocked += this.IsMovementBlocked,
            () => Hook_Mob.moveBlocked -= this.IsMovementBlocked);

        this.hooks.Subscribe(
            () => Hook_OldMobSkill.update += this.UpdateSkill,
            () => Hook_OldMobSkill.update -= this.UpdateSkill);

        this.hooks.Subscribe(
            () => Hook_OldSkill.isReady += this.IsSkillReady,
            () => Hook_OldSkill.isReady -= this.IsSkillReady);
        this.hooks.Subscribe(
            () => Hook_OldSkill.prepare += this.PrepareSkill,
            () => Hook_OldSkill.prepare -= this.PrepareSkill);

        this.drops.RegisterHooks(this.hooks);
    }

    protected override void OnDispose() => this.hooks.Dispose();

    void IOnMobDying.OnMobDying(MobDeathContext death)
        => this.SuppressDrops(death, discardQueuedDrops: true);

    void IOnExtendedMobDropCapture.OnExtendedMobDropCapture(MobDeathContext death)
        => this.SuppressDrops(death, discardQueuedDrops: false);

    private void SuppressDrops(MobDeathContext death, bool discardQueuedDrops)
    {
        if (this.IsDisposed)
        {
            return;
        }

        if (discardQueuedDrops)
        {
            death.DiscardQueuedDrops();
        }
        death.CaptureLootDrops(this.drops, static drop => drop.destroy());
    }

    EventResult<bool> IOnMobDeathRequested.ShouldSuppressMobDeath(Mob mob)
        => this.session.ClientWorld?.IsDeathSuppressed(mob) == true ? new(true) : default;

    private bool AllowReplicaUpdate(Hook_Mob.orig_canUpdate orig, Mob self)
        => this.session.ClientWorld?.IsReplicatedMob(self) == true || orig(self);

    private bool LockReplicaAi(Hook_Mob.orig_aiLocked orig, Mob self)
        => this.session.ClientWorld?.IsReplicatedMob(self) == true || orig(self);

    private bool IsSkillReady(Hook_OldSkill.orig_isReady orig, OldSkill self)
        => (self is OldMobSkill skill && this.session.ClientWorld?.SkillReplay.IsPreparingFromServer(skill) == true) || orig(self);

    private bool PrepareSkill(Hook_OldSkill.orig_prepare orig, OldSkill self, int? data)
    {
        var shouldSkipPrepareSkill = self is OldMobSkill skill && skill.owner is Mob mob && this.session.ClientWorld?.IsReplicatedMob(mob) == true
            && this.session.ClientWorld?.SkillReplay.IsPreparingFromServer(skill) != true;
        if (shouldSkipPrepareSkill)
        {
            return false;
        }
        return orig(self, data);
    }

    private void UpdateSkill(Hook_OldMobSkill.orig_update orig, OldMobSkill self)
    {
        if (self.owner is not Mob mob || this.session.ClientWorld?.IsReplicatedMob(mob) != true)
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
            if (this.session.ClientWorld.SkillReplay.RestoreAttackTarget(mob, self))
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
        => this.session.ClientWorld?.IsReplicatedMob(self) != true && orig(self);
}
