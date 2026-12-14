namespace DeadCellsMultiplayerX.Client.World.Mobs.Replication;

using System.Diagnostics.CodeAnalysis;
using dc;
using dc.en;
using dc.pr;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.World.Entities;
using DeadCellsMultiplayerX.Client.World.Frames;
using DeadCellsMultiplayerX.Client.World.Mobs;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.EntityEvents;
using DeadCellsMultiplayerX.Contracts.MobBehavior;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using DeadCellsMultiplayerX.Gameplay.Serialization;
using HaxeProxy.Runtime;
using Serilog;
using LevelMob = dc.level.Mob;

/// <summary>
/// Mob 类型的客户端处理器
/// </summary>
internal sealed class ClientMobReplicator(
    GuestGameSession session,
    MobSkillReplay skillReplay,
    WorldFrameHistory history,
    ClientEntityStore store,
    Action<string> requestResync) : IClientEntityKindHandler
{
    private static readonly ILogger Logger = Log.ForContext("SourceContext", "ClientMobReplicator");

    private readonly GuestGameSession session = session;
    private readonly MobSkillReplay skillReplay = skillReplay;
    private readonly Action<string> requestResync = requestResync;
    private readonly ClientEntityStore store = store;
    private readonly ClientMobStateApplier states = new(session, skillReplay, history);
    private readonly HashSet<Mob> suppressedDeaths = [with(ReferenceEqualityComparer.Instance)];

    private readonly HashSet<LevelKey> authoritativeLevels = [];
    // A pending spawn must not create an actor after an authoritative zero-life state.
    private readonly HashSet<uint> confirmedDead = [];
    private readonly HashSet<uint> localDeaths = [];

    private bool loggedFirstMob;

    public IEnumerable<Mob> All => this.store.Records
        .Where(record => record.Kind == EntityKind.Mob)
        .Select(record => this.store.GetByPointer(record.NativePointer))
        .OfType<Mob>();

    public EntityKind Kind => EntityKind.Mob;

    public bool ShouldTrack(EntitySpawn spawn) => !this.localDeaths.Contains(spawn.NetId);

    public bool IsDeathSuppressed(Mob mob) => mob != null && this.suppressedDeaths.Contains(mob);

    public bool TryGetMobForKillReport(Mob mob, out uint netId)
    {
        var mobDoesNotMatch = mob is not dc.en.mob.Boss;
        if (mobDoesNotMatch && this.store.TryGetNetId(mob, out netId) && !this.localDeaths.Contains(netId)
            && !this.confirmedDead.Contains(netId) && !this.IsDeathSuppressed(mob))
        {
            return true;
        }
        netId = 0;
        return false;
    }

    public bool RecordLocalDeath(Mob mob, uint netId)
        => this.TryGetMobForKillReport(mob, out var currentNetId) && currentNetId == netId
            && this.localDeaths.Add(netId);

    public void PredictDamage(PendingMobDamage damage) => this.states.PredictDamage(damage);

    public void ClearDamagePredictions() => this.states.ClearDamagePredictions();

    /// <inheritdoc />
    public bool TryCreate(EntitySpawn spawn, [NotNullWhen(true)] out HaxeProxyBase? native)
    {
        native = null;

        if (spawn == null
            || this.confirmedDead.Contains(spawn.NetId) || !this.ShouldTrack(spawn)
            || spawn.EntityData == null)
        {
            return false;
        }

        var entityDataIsEmpty = spawn.EntityData.Length == 0;
        if (entityDataIsEmpty)
        {
            return false;
        }

        var level = GameLevels.ResolveLevel(GuestGameSession.Game, spawn.LevelId, spawn.SubLevelIndex);
        if (level == null)
        {
            return false;
        }

        var levelKey = LevelKey.Make(spawn.LevelId, spawn.SubLevelIndex);
        var needsCleanup = !this.authoritativeLevels.Contains(levelKey);

        if (needsCleanup)
        {
            this.ClearLocalMobs([level]);
        }

        var descriptor = GameDataSerializer.Deserialize<LevelMob>(spawn.EntityData);

        if (descriptor == null)
        {
            return false;
        }

        descriptor.loots?.resize(0);
        descriptor.flawlessLoots?.resize(0);
        var mob = level.attachMob(descriptor);
        if (mob == null)
        {
            return false;
        }
        mob.disableAllPhysics(Ref<bool>.In(true));

        if (needsCleanup)
        {
            this.authoritativeLevels.Add(levelKey);
        }
        Logger.Verbose("Mob spawned on client: netId={NetId} level={LevelId}#{SubLevelIndex}",
            spawn.NetId, spawn.LevelId, spawn.SubLevelIndex);
        native = mob;
        return true;
    }

    /// <inheritdoc />
    public void Despawn(uint netId, HaxeProxyBase? native, EntityDespawnReason reason)
    {
        this.skillReplay.RemoveAttack(netId);
        try
        {
            if (native is not Mob mob || this.IsDeathSuppressed(mob))
            {
                return;
            }
            var reasonMatchesRange = reason is not (EntityDespawnReason.LevelUnloaded or EntityDespawnReason.Replaced);
            if (reasonMatchesRange)
            {
                ReplayMobDeath(mob);
                return;
            }

            this.suppressedDeaths.Add(mob);
            try
            {
                if (!mob.destroyed)
                {
                    mob.destroy();
                }
            }
            finally
            {
                this.suppressedDeaths.Remove(mob);
            }
        }
        finally
        {
            var stillTracked = this.store.GetRecord(netId) != null;
            this.states.Remove(netId, keepDamage: stillTracked);
            if (!stillTracked)
            {
                this.confirmedDead.Remove(netId);
            }
        }
    }

    /// <inheritdoc />
    public void OnWorldFrame(WorldFrame frame, Func<uint, bool> tryRecreate)
    {
        if (frame.Entities == null)
        {
            return;
        }

        var mobCount = 0;
        foreach (var state in frame.Entities)
        {
            if (state == null)
            {
                continue;
            }

            var kindDiffersFromMob = state.Kind != EntityKind.Mob;
            if (kindDiffersFromMob)
            {
                continue;
            }
            mobCount++;
            var lifeIsNonpositive = state.Life <= 0;
            if (lifeIsNonpositive)
            {
                this.confirmedDead.Add(state.NetId);
            }
            else
            {
                this.confirmedDead.Remove(state.NetId);
            }
        }

        this.RepairDestroyedMobs(frame, tryRecreate);

        var processedDamage = frame.ProcessedMobDamageCommands?.GetValueOrDefault(this.session.LocalGuid) ?? 0;
        foreach (var dynamic in frame.Entities)
        {
            if (dynamic == null)
            {
                continue;
            }

            var kindDiffersFromMobNow = dynamic.Kind != EntityKind.Mob;
            if (kindDiffersFromMobNow)
            {
                continue;
            }

            if (this.localDeaths.Contains(dynamic.NetId))
            {
                continue;
            }
            if (this.store.Get(dynamic.NetId) is Mob { destroyed: false, onDieDone: false } mob)
            {
                var lifeIsNonpositiveAndIsSupportedTarget = dynamic.Life <= 0 && MobDamage.IsSupportedTarget(mob);
                if (lifeIsNonpositiveAndIsSupportedTarget)
                {
                    ReplayMobDeath(mob);
                }
                else
                {
                    this.states.ApplyVitals(dynamic, mob, processedDamage);
                }
            }
            else
            {
                var getRecordIsMissing = this.store.GetRecord(dynamic.NetId) == null;
                if (getRecordIsMissing)
                {
                    this.requestResync("mob spawn missing");
                }
            }
        }
        var shouldLogFirstMobFrame = !this.loggedFirstMob && mobCount > 0;
        if (shouldLogFirstMobFrame)
        {
            this.loggedFirstMob = true;
            Logger.Information("First mob frame: epoch={Epoch} seq={Sequence} mobs={Mobs}",
                frame.Epoch, frame.Sequence, mobCount);
        }
    }

    /// <inheritdoc />
    public void Tick(long nowMs)
    {
        // Carry NetId with the record instead of querying it back through a receiver.
        foreach (var record in this.store.Records.Where(record => record.Kind == EntityKind.Mob).ToArray())
        {
            if (!this.localDeaths.Contains(record.NetId)
                && this.store.GetByPointer(record.NativePointer) is Mob { destroyed: false } mob)
            {
                this.states.InterpolateState(record.NetId, mob);
            }
        }
    }

    /// <inheritdoc />
    public void OnEpochReset()
    {
        // Entity pipeline releases all natives before resetting kind-specific state.
        this.states.Reset();
        this.skillReplay.ClearAttacks();
        this.authoritativeLevels.Clear();
        this.confirmedDead.Clear();
        this.localDeaths.Clear();
        this.suppressedDeaths.Clear();
        this.loggedFirstMob = false;
    }

    private static void ReplayMobDeath(Mob mob)
    {
        if (mob.destroyed)
        {
            return;
        }

        mob.life = 0;
        if (!mob.onDieDone)
        {
            MobDeath.InvokeNativeDeath(mob);
        }
    }

    private void RepairDestroyedMobs(WorldFrame frame, Func<uint, bool> tryRecreate)
    {
        foreach (var dynamic in frame.Entities)
        {
            if (dynamic == null)
            {
                continue;
            }

            var kindDiffersFromMobOrContainsNetId = dynamic.Kind != EntityKind.Mob || dynamic.Life <= 0
                || this.localDeaths.Contains(dynamic.NetId);
            if (kindDiffersFromMobOrContainsNetId)
            {
                continue;
            }
            var record = this.store.GetRecord(dynamic.NetId);
            var cannotRepairDestroyedMobsNow = record == null || this.store.GetByPointer(record.NativePointer) is Entity { destroyed: false };
            if (cannotRepairDestroyedMobsNow)
            {
                continue;
            }

            if (tryRecreate(dynamic.NetId) && this.store.Get(dynamic.NetId) is Mob mob)
            {
                this.states.RestoreSnapshot(dynamic, mob);
            }
        }
    }

    /// <inheritdoc />
    public void OnEntityEvent(EntityEvent evt)
    {
        if (evt is not MobModifierEvent mobEvt)
        {
            return;
        }

        if (this.localDeaths.Contains(mobEvt.NetId) || this.store.Get(mobEvt.NetId) is not Mob mob || mob.destroyed)
        {
            return;
        }

        this.skillReplay.Replay(mob, mobEvt);
    }

    /// <summary>
    /// Removes local mobs during world takeover and when a later sub-level is first replicated.
    /// </summary>
    public void ClearLocalMobs(IEnumerable<Level> levels)
    {
        var toDestroy = levels.SelectMany(static level => level.Active<Mob>())
            .Where(mob => !this.store.IsReplicated(mob)).ToArray();
        this.suppressedDeaths.UnionWith(toDestroy);
        try
        {
            foreach (var mob in toDestroy)
            {
                mob.destroy();
            }
        }
        finally
        {
            this.suppressedDeaths.ExceptWith(toDestroy);
        }
    }
}
