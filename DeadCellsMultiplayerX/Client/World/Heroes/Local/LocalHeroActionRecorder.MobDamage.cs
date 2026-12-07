namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

using dc;
using dc.en;
using dc.tool.atk;
using DeadCellsMultiplayerX.Client.World.Mobs.Replication;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Combat;

internal sealed partial class LocalHeroActionRecorder
{
    private readonly Queue<PendingMobDamage> pendingMobDamage = [];
    private MobDamageCapture? activeMobDamage;

    private sealed class MobDamageCapture(Mob mob, MobDamageCapture? parent)
    {
        public Mob Mob { get; } = mob;
        public MobDamageCapture? Parent { get; } = parent;
        public long NestedLifeLoss { get; set; }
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
        var world = this.session.ClientWorld;
        var action = NativeMobDamage.IsDirectHeroAttack(mob, hit) && hit.source is Hero hero && this.CanRecord(hero)
            ? this.FindHitKillAction(hit) : null;
        var netId = action != null && world != null && mob.life > 0
            && world.TryGetMobForKillReport(mob, out var id) ? id : 0;
        if (ancestor == null && netId == 0)
        {
            orig(target, hit);
            return;
        }

        var previousLife = System.Math.Max(0, mob.life);
        var uncappedDamage = netId != 0 && NativeMobDamage.HasUncappedHitDamage(mob) ? hit.finalDmg : 0;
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
        if (netId == 0 || world == null || action?.Generation != this.generation || damage <= 0
            || !ReferenceEquals(world, this.session.ClientWorld))
        {
            return;
        }

        var lifeLost = (int)System.Math.Min(damage, previousLife);
        var reportedDamage = mob.onDieDone && lifeLost == previousLife && uncappedDamage > lifeLost
            ? NativeMobDamage.GetLethalDamage(lifeLost, uncappedDamage, hit.inflictedDmg)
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
        if (this.pendingMobDamage.Count == 0 && this.pendingMobKills.Count == 0)
        {
            return;
        }
        var hero = this.LocalHero;
        if (hero == null || !this.CanRecord(hero))
        {
            return;
        }

        // A generation change clears both queues and their pending health predictions.
        this.ObserveLevel(hero);
        while (this.Commands.PendingCount < batchSize && this.pendingMobDamage.TryPeek(out var damage))
        {
            if (!this.RecordCommand(hero, damage.Report, out var commandId, damage.ActionId))
            {
                break;
            }
            damage.CommandId = commandId;
            this.pendingMobDamage.TryDequeue(out _);
        }
        while (this.Commands.PendingCount < batchSize && this.pendingMobKills.TryPeek(out var kill))
        {
            if (!this.RecordCommand(hero, new MobKillReportData(kill.NetId), kill.ActionId))
            {
                break;
            }
            this.pendingMobKills.TryDequeue(out _);
        }
    }

    private void ClearMobReports()
    {
        this.pendingMobKills.Clear();
        this.pendingMobDamage.Clear();
        this.session.ClientWorld?.ClearMobDamagePredictions();
    }
}
