namespace DeadCellsMultiplayerX.Client.World.Mobs.Replication;

using System.Diagnostics.CodeAnalysis;
using dc;
using dc.en;
using dc.pr;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.World.Entities;
using DeadCellsMultiplayerX.Client.World.Frames;
using DeadCellsMultiplayerX.Client.World.Mobs.Behavior;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.EntityEvents;
using DeadCellsMultiplayerX.Contracts.MobBehavior;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Combat;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Death;
using DeadCellsMultiplayerX.Engine.Serialization;
using DeadCellsMultiplayerX.Engine.Utilities;
using HaxeProxy.Runtime;
using Serilog;
using LevelMob = dc.level.Mob;

/// <summary>
/// Mob 类型的客户端处理器
/// </summary>
internal sealed class ClientMobReplicator(
    GuestGameSession session,
    ClientMobModifierRegistry mobModifiers,
    WorldFrameHistory history,
    ClientEntityStore store,
    Action<string> requestResync) : IClientEntityKindHandler
{
    private static readonly ILogger Logger = Log.ForContext("SourceContext", "ClientMobReplicator");

    private readonly GuestGameSession session = session;
    private readonly ClientMobModifierRegistry mobModifiers = mobModifiers;
    private readonly Action<string> requestResync = requestResync;
    private readonly ClientEntityStore store = store;
    private readonly ClientMobStateApplier states = new(session, mobModifiers, history);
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
        if (mob is not dc.en.mob.Boss && this.store.TryGetNetId(mob, out netId) && !this.localDeaths.Contains(netId)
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
            || spawn.EntityData == null
            || spawn.EntityData.Length == 0)
        {
            return false;
        }

        var level = LevelUtils.ResolveLevel(GuestGameSession.Game, spawn.LevelId, spawn.SubLevelIndex);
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
    public void OnCreated(EntitySpawn spawn, HaxeProxyBase native)
    {
        if (native is not Mob mob)
        {
            return;
        }

        if (!this.mobModifiers.TryAttach(mob, this.session.SyncedTimeMs))
        {
            return;
        }

        this.mobModifiers.DispatchInitSkills(
            mob, mob.oldSkills, mob.skills, this.session.SyncedTimeMs);
    }

    /// <inheritdoc />
    public void Despawn(uint netId, HaxeProxyBase? native, EntityDespawnReason reason)
    {
        this.mobModifiers.RemoveAttack(netId);
        try
        {
            if (native is Mob mob)
            {
                try
                {
                    this.mobModifiers.Detach(mob);
                }
                finally
                {
                    if (!this.IsDeathSuppressed(mob))
                    {
                        if (reason is EntityDespawnReason.LevelUnloaded or EntityDespawnReason.Replaced)
                        {
                            // The index has already been detached; keep death hooks suppressed during destroy.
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
                        else
                        {
                            ReplayMobDeath(mob);
                        }
                    }
                }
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
            if (state == null || state.Kind != EntityKind.Mob)
            {
                continue;
            }
            mobCount++;
            if (state.Life <= 0)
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
            if (dynamic == null || dynamic.Kind != EntityKind.Mob)
            {
                continue;
            }

            if (this.localDeaths.Contains(dynamic.NetId))
            {
                continue;
            }
            if (this.store.Get(dynamic.NetId) is Mob { destroyed: false, onDieDone: false } mob)
            {
                if (dynamic.Life <= 0 && NativeMobDamage.IsSupportedTarget(mob))
                {
                    ReplayMobDeath(mob);
                }
                else
                {
                    this.states.ApplyVitals(dynamic, mob, processedDamage);
                }
            }
            else if (this.store.GetRecord(dynamic.NetId) == null)
            {
                this.requestResync("mob spawn missing");
            }
        }
        if (!this.loggedFirstMob && mobCount > 0)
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
                this.states.InterpolateState(record.NetId, mob, nowMs);
            }
        }
    }

    /// <inheritdoc />
    public void OnEpochReset()
    {
        // Entity pipeline releases all natives before resetting kind-specific state.
        this.states.Reset();
        this.mobModifiers.ClearAttacks();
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
            MobDeathHooks.InvokeNativeDeath(mob);
        }
    }

    private void RepairDestroyedMobs(WorldFrame frame, Func<uint, bool> tryRecreate)
    {
        foreach (var dynamic in frame.Entities)
        {
            if (dynamic == null || dynamic.Kind != EntityKind.Mob || dynamic.Life <= 0
                || this.localDeaths.Contains(dynamic.NetId))
            {
                continue;
            }
            var record = this.store.GetRecord(dynamic.NetId);
            if (record == null || this.store.GetByPointer(record.NativePointer) is Entity { destroyed: false })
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

        this.mobModifiers.DispatchClientEvent(
            mob, mobEvt, this.session.SyncedTimeMs);
    }

    /// <summary>
    /// Removes local mobs during world takeover and when a later sub-level is first replicated.
    /// </summary>
    public void ClearLocalMobs(IEnumerable<Level> levels)
    {
        var toDestroy = new List<Mob>();
        foreach (var level in levels)
        {
            var entities = level.entities;
            if (entities == null)
            {
                continue;
            }
            for (var i = 0; i < entities.length; i++)
            {
                if (entities.getDyn(i) is Mob mob
                    && !this.store.IsReplicated(mob)
                    && !mob.destroyed)
                {
                    toDestroy.Add(mob);
                }
            }
        }

        foreach (var mob in toDestroy)
        {
            this.suppressedDeaths.Add(mob);
        }

        foreach (var mob in toDestroy)
        {
            mob.destroy();
        }

        foreach (var mob in toDestroy)
        {
            this.suppressedDeaths.Remove(mob);
        }
    }
}
