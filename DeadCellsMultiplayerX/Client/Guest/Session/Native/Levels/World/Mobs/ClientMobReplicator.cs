namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Mobs;

using System.Diagnostics.CodeAnalysis;
using dc.en;
using dc.pr;
using dc;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Entities;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Frames;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Heroes.Remote;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.EntityEvents;
using DeadCellsMultiplayerX.Contracts.MobBehavior;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using DeadCellsMultiplayerX.Gameplay.Serialization;
using HaxeProxy.Runtime;
using ModCore.Events;
using Serilog;
using LevelMob = dc.level.Mob;

/// <summary>
/// Mob 类型的客户端处理器
/// </summary>
internal sealed class ClientMobReplicator : IClientEntityKindHandler, IOnMobDeathRequested, IDisposable
{
    private static readonly ILogger Logger = Log.ForContext("SourceContext", "ClientMobReplicator");

    private readonly GuestGameSession session;
    internal MobSkillReplay Skills { get; }
    private readonly Action<string> requestResync;
    private readonly ClientEntityStore store;
    private readonly ClientMobStateApplier states;
    private readonly HashSet<Mob> suppressedDeaths = [with(ReferenceEqualityComparer.Instance)];

    private readonly HashSet<LevelKey> authoritativeLevels = [];
    // A pending spawn must not create an actor after an authoritative zero-life state.
    private readonly HashSet<uint> confirmedDead = [];
    private readonly HashSet<uint> localDeaths = [];

    private bool loggedFirstMob;

    private readonly HookGroup hooks = new();

    public ClientMobReplicator(GuestGameSession session, RemoteHeroes heroes,
        WorldFrameHistory history, ClientEntityStore store, Action<string> requestResync)
    {
        this.session = session;
        this.Skills = new(session, store, heroes);
        this.store = store;
        this.requestResync = requestResync;
        this.states = new(session, this.Skills, history);
        this.hooks.Listen(this);
        this.hooks.Subscribe(
            () => Hook_Mob.aiLocked += this.LockReplicaAi,
            () => Hook_Mob.aiLocked -= this.LockReplicaAi);

        this.hooks.Subscribe(
            () => Hook_Mob.canUpdate += this.AllowReplicaUpdate,
            () => Hook_Mob.canUpdate -= this.AllowReplicaUpdate);

        this.hooks.Subscribe(
            () => Hook_Mob.moveBlocked += this.IsMovementBlocked,
            () => Hook_Mob.moveBlocked -= this.IsMovementBlocked);
    }

    public void Dispose()
    {
        this.hooks.Dispose();
        this.Skills.Dispose();
    }

    internal bool IsReplicated(Mob mob) => this.store.IsReplicated(mob);

    internal bool TryGet(uint netId, out Mob mob)
    {
        if (this.store.Get(netId) is Mob typed && !typed.destroyed)
        {
            mob = typed;
            return true;
        }

        mob = null!;
        return false;
    }

    EventResult<bool> IOnMobDeathRequested.ShouldSuppressMobDeath(Mob mob)
        => this.IsDeathSuppressed(mob) ? new(true) : default;

    private bool AllowReplicaUpdate(Hook_Mob.orig_canUpdate orig, Mob self)
        => this.store.IsReplicated(self) || orig(self);

    private bool LockReplicaAi(Hook_Mob.orig_aiLocked orig, Mob self)
        => this.store.IsReplicated(self) || orig(self);

    private bool IsMovementBlocked(Hook_Mob.orig_moveBlocked orig, Mob self)
        => !this.store.IsReplicated(self) && orig(self);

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

        var level = GameLevels.ResolveLevel(Game.Class.ME, spawn.LevelId, spawn.SubLevelIndex);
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
        this.Skills.RemoveAttack(netId);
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
        this.Skills.ClearAttacks();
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

        this.Skills.Replay(mob, mobEvt);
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
