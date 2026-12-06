namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

using System.Runtime.CompilerServices;
using dc;
using dc.en;
using dc.tool.atk;
using dc.tool.skill;
using DeadCellsMultiplayerX.Client.World;
using DeadCellsMultiplayerX.Contracts.HeroMessages;

internal sealed partial class LocalHeroActionRecorder
{
    private readonly ConditionalWeakTable<OldSkill, KillAction> killActions = [];
    private readonly ConditionalWeakTable<AttackData, KillAction> mobHitActions = [];
    private KillAction? activeKillAction;

    private sealed record KillAction(long Id, int Generation);

    private KillAction? FindKillAction(OldSkill? skill)
        => skill != null && this.killActions.TryGetValue(skill, out var action) && action.Generation == this.generation
            ? action : null;

    private KillAction? FindEmitterKillAction(Entity? entity)
        => entity != null && this.particleEmitters.TryGetValue(entity, out var emitter) && emitter.Generation == this.generation
            ? emitter.Action : null;

    private KillAction? FindHitKillAction(AttackData attack)
    {
        var fromEmitter = this.FindEmitterKillAction(attack.carrier) ?? this.FindEmitterKillAction(attack.source);
        if (fromEmitter != null)
        {
            return fromEmitter;
        }
        if (attack.source is Mob || !this.OwnsAttack(attack))
        {
            return null;
        }

        // An older projectile must never take the action ID of the weapon's current swing.
        return this.activeKillAction ?? (attack.carrier is null or Hero
            ? this.FindKillAction(attack.sourceWeapon?.get_curSkill()) : null);
    }

    private void Hook_Mob_onDie(Hook_Mob.orig_onDie orig, Mob mob)
    {
        var world = this.session.ClientWorld;
        var attack = mob.lastAtkData;
        var owner = attack == null ? null : this.FindParticleAttackOwner(attack);
        KillAction? action = null;
        if (owner != null && attack != null && !this.mobHitActions.TryGetValue(attack, out action))
        {
            action = this.FindEmitterKillAction(attack.carrier) ?? this.FindEmitterKillAction(attack.source);
        }
        if (owner != null && world != null && action?.Generation == this.generation
            && world.TryGetMobForKillReport(mob, out var netId))
        {
            this.WithWeaponEffectOwner(owner, () => orig(mob), action);
            this.ReportMobKill(world, owner, mob, netId, action);
            return;
        }

        orig(mob);
    }

    private void ReportMobKill(ClientWorld world, Hero hero, Mob mob, uint netId, KillAction action)
    {
        if ((!mob.destroyed && !mob.onDieDone && mob.life > 0)
            || !ReferenceEquals(world, this.session.ClientWorld) || action.Generation != this.ObserveLevel(hero)
            || !world.TryGetMobForKillReport(mob, out var currentNetId) || currentNetId != netId)
        {
            return;
        }

        if (this.RecordCommand(hero, new MobKillReportData(netId), action.Id))
        {
            world.PredictMobDeath(netId, action.Id, action.Generation, this.session.SyncedTimeMs);
        }
    }
}
