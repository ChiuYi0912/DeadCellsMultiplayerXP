namespace DeadCellsMultiplayerX.Client.World.Mobs.Replication;

using dc.en;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.World.Animation;
using DeadCellsMultiplayerX.Client.World.Frames;
using DeadCellsMultiplayerX.Client.World.Mobs;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Gameplay.Mobs;

/// <summary>Applies sampled motion, animation, affects and vitals; does not create, kill or repair mobs.</summary>
internal sealed class ClientMobStateApplier(
    GuestGameSession session, MobSkillReplay skillReplay, WorldFrameHistory history)
{
    private readonly GuestGameSession session = session;
    private readonly MobSkillReplay skillReplay = skillReplay;
    private readonly WorldFrameHistory history = history;
    private readonly ClientMobAffectState affectState = new();
    private readonly Dictionary<uint, SpriteAnimationPlayer> animations = [];
    private readonly Dictionary<uint, List<PendingMobDamage>> predictedDamage = [];

    public void PredictDamage(PendingMobDamage damage)
    {
        var netId = damage.Report.MobNetId;
        if (!this.predictedDamage.TryGetValue(netId, out var pending))
        {
            pending = [];
            this.predictedDamage.Add(netId, pending);
        }
        pending.Add(damage);
    }

    public void ClearDamagePredictions() => this.predictedDamage.Clear();

    public void ApplyVitals(EntityDynamic state, Mob mob, long processedDamage)
    {
        if (!MobDamage.IsSupportedTarget(mob))
        {
            return;
        }

        long remainingDamage = 0;
        if (this.predictedDamage.TryGetValue(state.NetId, out var pending))
        {
            pending.RemoveAll(hit => hit.CommandId > 0 && hit.CommandId <= processedDamage);
            var pendingIsEmpty = pending.Count == 0;
            if (pendingIsEmpty)
            {
                this.predictedDamage.Remove(state.NetId);
            }
            else
            {
                remainingDamage = pending.Sum(static hit => (long)hit.Report.Damage);
            }
        }
        mob.maxLife = state.MaxLife;
        mob.life = state.Life > 0 ? (int)Math.Max(1L, state.Life - remainingDamage) : 0;
    }

    public void InterpolateState(uint netId, Mob mob)
    {
        var nowSec = this.session.SyncedTimeMs / 1000.0;

        if (mob.destroyed)
        {
            return;
        }
        if (!this.history.TryGetEntityBracket(
                netId, nowSec,
                out var prev, out var next,
                out var alpha, out var renderTimeSec))
        {
            this.affectState.ExpireIfDue(netId, mob, nowSec);
            return;
        }
        var sample = PoseInterpolator.Interpolate(
            prev.Pos, next.Pos, alpha);

        mob.setPosCase(
            sample.Cx, sample.Cy, sample.Xr, sample.Yr);
        mob.dir = sample.Dir;
        mob.dx = 0;
        mob.dy = 0;
        mob.bdx = 0;
        mob.bdy = 0;

        if (mob.destroyed)
        {
            return;
        }
        this.SyncAnimation(netId, mob, prev.Animation, next.Animation, renderTimeSec);

        this.affectState.SyncAffectsFromSnapshot(
            netId, mob, next.Affects ?? prev.Affects, nowSec);

        if (!MobDamage.IsSupportedTarget(mob))
        {
            var serverLife = (int)Math.Round(prev.Life + ((next.Life - prev.Life) * alpha));
            mob.life = serverLife;
            mob.maxLife = next.MaxLife;
        }
    }

    public void RestoreSnapshot(EntityDynamic dynamic, Mob mob)
    {
        if (mob.destroyed)
        {
            return;
        }
        PoseInterpolator.SetPosition(
            mob,
            dynamic.Pos.CX + dynamic.Pos.XR,
            dynamic.Pos.CY + dynamic.Pos.XY);
        mob.dir = dynamic.Pos.DIR;
        mob.dx = dynamic.Pos.DX;
        mob.dy = dynamic.Pos.DY;
        mob.bdx = dynamic.Pos.BDX;
        mob.bdy = dynamic.Pos.BDY;

        mob.life = dynamic.Life;
        mob.maxLife = dynamic.MaxLife;
        var nowSec = this.session.SyncedTimeMs / 1000.0;
        if (mob.destroyed)
        {
            return;
        }
        this.SyncAnimation(dynamic.NetId, mob, null, dynamic.Animation?.CurrentOnly(), nowSec);

        this.affectState.SyncAffectsFromSnapshot(
            dynamic.NetId, mob, dynamic.Affects, nowSec);
    }

    public void Remove(uint netId, bool keepDamage)
    {
        if (!keepDamage)
        {
            this.predictedDamage.Remove(netId);
        }
        this.ReleaseAnimation(netId);
        this.affectState.Remove(netId);
    }

    public void Reset()
    {
        foreach (var animation in this.animations.Values)
        {
            animation.Reset();
        }
        this.animations.Clear();
        this.ClearDamagePredictions();
        this.affectState.Reset();
    }

    private void SyncAnimation(uint netId, Mob mob, AnimationSnapshot? previous, AnimationSnapshot? next,
        double renderTimeSec)
    {
        // Replacing the native cast clip discards its frame/end callbacks before the skill releases.
        if (this.skillReplay.IsPlayingNativeAttack(mob))
        {
            this.ReleaseAnimation(netId);
            return;
        }

        var previousIsMissingAndNextIsMissing = previous == null && next == null;
        if (previousIsMissingAndNextIsMissing)
        {
            return;
        }

        if (!this.animations.TryGetValue(netId, out var animation))
        {
            animation = new SpriteAnimationPlayer();
            this.animations.Add(netId, animation);
        }

        animation.SyncAnimation(mob.spr, previous, next, renderTimeSec);
    }

    private void ReleaseAnimation(uint netId)
    {
        if (this.animations.Remove(netId, out var animation))
        {
            animation.Reset();
        }
    }
}
