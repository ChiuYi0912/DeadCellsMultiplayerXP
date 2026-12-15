namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Doors;

using System.Diagnostics.CodeAnalysis;
using dc.en.inter.door;
using dc.en.inter;
using dc.en;
using dc.pr;
using dc;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Entities;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Doors;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Gameplay.Loot;
using DeadCellsMultiplayerX.Gameplay.Serialization;
using HaxeProxy.Runtime;

internal sealed class ClientDoorReplicator : IClientEntityKindHandler, IDisposable
{
    private readonly GuestGameSession session;
    private readonly ClientEntityStore store;
    private const long ReportTimeoutMs = 5000;
    private readonly HookGroup hooks = new();
    private readonly HashSet<nint> initializedLevels = [];
    private readonly Dictionary<uint, TrackedDoor> doors = [];

    public EntityKind Kind => EntityKind.Door;

    internal ClientDoorReplicator(GuestGameSession session, ClientEntityStore store)
    {
        this.session = session;
        this.store = store;

        this.hooks.Subscribe(
            () => Hook_TriggeredDoor.onDistantTrigger += this.OnDistantTrigger,
            () => Hook_TriggeredDoor.onDistantTrigger -= this.OnDistantTrigger);
    }

    public void Dispose() => this.hooks.Dispose();

    public bool TryCreate(EntitySpawn spawn, [NotNullWhen(true)] out HaxeProxyBase? native)
    {
        native = null;
        var level = GameLevels.ResolveLevel(Game.Class.ME, spawn.LevelId, spawn.SubLevelIndex);
        if (level == null)
        {
            return false;
        }

        var entityDataIsEmpty = spawn.EntityData.Length == 0;
        if (entityDataIsEmpty)
        {
            return false;
        }

        var door = GameDataSerializer.Deserialize<Door>(spawn.EntityData);
        if (door == null)
        {
            return false;
        }

        this.TakeOver(level);
        if (!DoorReplication.Attach(level, door))
        {
            return false;
        }

        native = door;
        return true;
    }

    public void OnCreated(EntitySpawn spawn, HaxeProxyBase native)
        => this.doors[spawn.NetId] = new TrackedDoor();

    public void Despawn(uint netId, HaxeProxyBase? native, EntityDespawnReason reason)
    {
        this.doors.Remove(netId);
        if (native is Door door && !door.destroyed)
        {
            DoorReplication.Destroy(door);
        }
    }

    public void OnWorldFrame(WorldFrame frame, Func<uint, bool> tryRecreate)
    {
        var game = Game.Class.ME;
        foreach (var level in GameLevels.Loaded(game))
        {
            this.TakeOver(level);
        }

        foreach (var entity in frame.Entities)
        {
            var kindDiffersFromExpectedKind = entity.Kind != this.Kind;
            if (kindDiffersFromExpectedKind || entity.Door is not DoorState state)
            {
                continue;
            }
            var getHasMatchingDestroyed = this.store.Get(entity.NetId) is Door { destroyed: true };
            if (getHasMatchingDestroyed)
            {
                tryRecreate(entity.NetId);
            }
            if (this.store.Get(entity.NetId) is not Door door || door.destroyed || !this.doors.TryGetValue(entity.NetId, out var tracked))
            {
                continue;
            }

            var doorLevel = door._level;
            if (entity.ConsumedDoorTriggers != null && doorLevel != null)
            {
                foreach (var trigger in entity.ConsumedDoorTriggers)
                {
                    var applied = tracked.AppliedTriggers ??= [];
                    if (!applied.Contains(trigger) && DoorTriggers.Resolve(doorLevel, trigger) is { } source)
                    {
                        DoorTriggers.MarkConsumed(source);
                        var sourceAndNotClosed = source is PressurePlate && !state.Closed;
                        if (sourceAndNotClosed)
                        {
                            door.applyPermanentlyOpen();
                        }
                        applied.Add(trigger);
                    }
                }
            }

            var nowMs = this.session.SyncedTimeMs;
            var pending = tracked.Pending;
            if (pending.HasValue)
            {
                var stateMatchesExpectedStateOrHasHeroEvents = state == pending.Value.State || nowMs >= pending.Value.ExpiresAt
                || frame.HeroEvents.Any(message => message.CommandId == pending.Value.CommandId
                    && message.TypeId == HeroMessageIds.CommandResult
                    && message.CasterGuid == this.session.LocalGuid);
                if (stateMatchesExpectedStateOrHasHeroEvents)
                {
                    tracked.Pending = null;
                }
            }

            var current = DoorReplication.Capture(door);
            this.Observe(entity.NetId, door, tracked, current, game?.hero, nowMs);
            var hasPendingOrHasBeforeReport = tracked.Pending != null || tracked.BeforeReport != null;
            if (hasPendingOrHasBeforeReport)
            {
                continue;
            }

            var observedIsMissingOrCurrentDiffersFromState = tracked.Observed == null || current != state;
            if (observedIsMissingOrCurrentDiffersFromState)
            {
                DoorReplication.RestoreState(door, state, animate: tracked.Observed != null);
            }

            tracked.Observed = DoorReplication.Capture(door);
        }
    }

    public void Tick(long nowMs)
    {
        var hero = Game.Class.ME?.hero;
        var heroLevel = hero?._level;
        if (hero == null || hero.destroyed || hero.life <= 0 || heroLevel == null)
        {
            return;
        }

        foreach (var (netId, tracked) in this.doors)
        {
            var hasObserved = tracked.Observed != null;
            if (hasObserved && this.store.Get(netId) is Door door && !door.destroyed
                && door._level?.HashlinkPointer == heroLevel.HashlinkPointer)
            {
                this.Observe(netId, door, tracked, DoorReplication.Capture(door), hero, nowMs);
            }
        }
    }

    public void OnEpochReset()
    {
        this.initializedLevels.Clear();
        this.doors.Clear();
    }

    private void OnDistantTrigger(Hook_TriggeredDoor.orig_onDistantTrigger orig, TriggeredDoor door, Interactive source, Entity by)
    {
        if (!this.store.TryGetNetId(door, out var netId) || !this.doors.TryGetValue(netId, out var tracked))
        {
            orig(door, source, by);
            return;
        }

        if (!this.session.Actions.IsLocalHero(DoorTriggers.GetHero(by)))
        {
            return;
        }

        var before = DoorReplication.Capture(door);
        orig(door, source, by);
        var beforeDiffersFromCapture = before != DoorReplication.Capture(door);
        if (beforeDiffersFromCapture)
        {
            tracked.Observed ??= before;
            tracked.BeforeReport ??= before;
            if (DoorTriggers.GetOneShotKey(source) is DoorTriggerKey trigger)
            {
                tracked.ConsumedTrigger = trigger;
            }
        }
    }

    private void Observe(uint netId, Door door, TrackedDoor tracked, DoorState current, Hero? hero, long nowMs)
    {
        var heroLevel = hero?._level;
        if (hero == null || hero.destroyed || hero.life <= 0 || heroLevel == null || door._level?.HashlinkPointer != heroLevel.HashlinkPointer)
        {
            tracked.BeforeReport = null;
            tracked.ConsumedTrigger = null;
            return;
        }
        if (tracked.Observed is not DoorState previous)
        {
            return;
        }
        var previousDiffersFromCurrent = previous != current;
        if (previousDiffersFromCurrent)
        {
            tracked.BeforeReport ??= previous;
            tracked.Observed = current;
        }
        var hasPendingNow = tracked.Pending != null;
        if (hasPendingNow || tracked.BeforeReport is not DoorState before)
        {
            return;
        }
        var isDoorStateAlreadyCurrent = before == current && tracked.ConsumedTrigger == null;
        if (isDoorStateAlreadyCurrent)
        {
            tracked.BeforeReport = null;
            return;
        }

        var report = new DoorStateReportData
        {
            NetId = netId,
            Previous = before,
            State = current,
            ConsumedTrigger = tracked.ConsumedTrigger,
        };
        if (this.session.Actions.RecordCommand(hero, report, out var commandId))
        {
            tracked.Pending = new PendingReport(commandId, nowMs + ReportTimeoutMs, current);
            tracked.BeforeReport = null;
            tracked.ConsumedTrigger = null;
        }
    }

    private void TakeOver(Level level)
    {
        var entities = level.entities;
        var cannotTakeOver = level.map == null || entities == null || !this.initializedLevels.Add(level.HashlinkPointer);
        if (cannotTakeOver)
        {
            return;
        }

        var localDoors = DoorReplication.GetDoors(level).Where(door => !this.store.IsReplicated(door)).ToArray();
        var localKeys = level.Active<dc.en.loot.PreciousItem>()
            .Where(item => !this.store.IsReplicated(item) && LootRules.IsDoorKey(item)).ToArray();
        foreach (var door in localDoors)
        {
            DoorReplication.Destroy(door);
        }
        foreach (var key in localKeys)
        {
            key.destroy();
        }
    }

    private sealed class TrackedDoor
    {
        public DoorState? Observed { get; set; }

        public DoorState? BeforeReport { get; set; }

        public DoorTriggerKey? ConsumedTrigger { get; set; }

        public HashSet<DoorTriggerKey>? AppliedTriggers { get; set; }

        public PendingReport? Pending { get; set; }
    }

    private readonly record struct PendingReport(long CommandId, long ExpiresAt, DoorState State);
}
