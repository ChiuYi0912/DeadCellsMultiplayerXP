namespace DeadCellsMultiplayerX.Client.World.Doors;

using System.Diagnostics.CodeAnalysis;
using dc;
using dc.en;
using dc.en.inter;
using dc.en.inter.door;
using dc.pr;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.World.Entities;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Doors;
using DeadCellsMultiplayerX.Engine.Adapters.Loot;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Engine.Serialization;
using DeadCellsMultiplayerX.Engine.Utilities;
using HaxeProxy.Runtime;

internal sealed class ClientDoorReplicator(GuestGameSession session, ClientEntityStore store) : IClientEntityKindHandler, IDisposable
{
    private const long ReportTimeoutMs = 5000;
    private readonly HookGroup hooks = new();
    private readonly HashSet<nint> initializedLevels = [];
    private readonly Dictionary<uint, TrackedDoor> doors = [];

    public EntityKind Kind => EntityKind.Door;

    public void Start() => this.hooks.Subscribe(
        () => Hook_TriggeredDoor.onDistantTrigger += this.OnDistantTrigger,
        () => Hook_TriggeredDoor.onDistantTrigger -= this.OnDistantTrigger
    );

    public void Dispose() => this.hooks.Dispose();

    public bool TryCreate(EntitySpawn spawn, [NotNullWhen(true)] out HaxeProxyBase? native)
    {
        native = null;
        var level = LevelUtils.ResolveLevel(GuestGameSession.Game, spawn.LevelId, spawn.SubLevelIndex);
        if (level == null || spawn.EntityData.Length == 0)
        {
            return false;
        }

        var door = GameDataSerializer.Deserialize<Door>(spawn.EntityData);
        if (door == null)
        {
            return false;
        }

        this.TakeOver(level);
        if (!NativeDoor.Deserialize(level, door))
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
            NativeDoor.Destroy(door);
        }
    }

    public void OnWorldFrame(WorldFrame frame, Func<uint, bool> tryRecreate)
    {
        var game = GuestGameSession.Game;
        var levels = game?.subLevels;
        if (levels != null)
        {
            for (var i = 0; i < levels.length; i++)
            {
                if (levels.getDyn(i) is Level level)
                {
                    this.TakeOver(level);
                }
            }
        }

        foreach (var entity in frame.Entities)
        {
            if (entity.Kind != this.Kind || entity.Door is not DoorState state)
            {
                continue;
            }
            if (store.Get(entity.NetId) is Door { destroyed: true })
            {
                tryRecreate(entity.NetId);
            }
            if (store.Get(entity.NetId) is not Door door || door.destroyed || !this.doors.TryGetValue(entity.NetId, out var tracked))
            {
                continue;
            }

            var doorLevel = door._level;
            if (entity.ConsumedDoorTriggers != null && doorLevel != null)
            {
                foreach (var trigger in entity.ConsumedDoorTriggers)
                {
                    var applied = tracked.AppliedTriggers ??= [];
                    if (!applied.Contains(trigger) && NativeDoorTrigger.Resolve(doorLevel, trigger) is { } source)
                    {
                        NativeDoorTrigger.MarkConsumed(source);
                        if (source is PressurePlate && !state.Closed)
                        {
                            door.applyPermanentlyOpen();
                        }
                        applied.Add(trigger);
                    }
                }
            }

            var nowMs = session.SyncedTimeMs;
            var pending = tracked.Pending;
            if (pending.HasValue)
            {
                if (state == pending.Value.State || nowMs >= pending.Value.ExpiresAt
                || frame.HeroEvents.Any(message => message.CommandId == pending.Value.CommandId
                    && message.TypeId == HeroMessageIds.CommandResult
                    && message.CasterGuid == session.LocalGuid))
                {
                    tracked.Pending = null;
                }
            }

            var current = NativeDoor.Capture(door);
            this.Observe(entity.NetId, door, tracked, current, game?.hero, nowMs);
            if (tracked.Pending != null || tracked.BeforeReport != null)
            {
                continue;
            }

            if (tracked.Observed == null || current != state)
            {
                NativeDoor.Apply(door, state, animate: tracked.Observed != null);
            }

            tracked.Observed = NativeDoor.Capture(door);
        }
    }

    public void Tick(long nowMs)
    {
        var hero = GuestGameSession.Game?.hero;
        var heroLevel = hero?._level;
        if (hero == null || hero.destroyed || hero.life <= 0 || heroLevel == null)
        {
            return;
        }

        foreach (var (netId, tracked) in this.doors)
        {
            if (tracked.Observed != null && store.Get(netId) is Door door && !door.destroyed
                && door._level?.HashlinkPointer == heroLevel.HashlinkPointer)
            {
                this.Observe(netId, door, tracked, NativeDoor.Capture(door), hero, nowMs);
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
        if (!store.TryGetNetId(door, out var netId) || !this.doors.TryGetValue(netId, out var tracked))
        {
            orig(door, source, by);
            return;
        }

        if (!session.IsLocalHero(NativeDoorTrigger.GetHero(by)))
        {
            return;
        }

        var before = NativeDoor.Capture(door);
        orig(door, source, by);
        if (before != NativeDoor.Capture(door))
        {
            tracked.Observed ??= before;
            tracked.BeforeReport ??= before;
            if (NativeDoorTrigger.GetOneShotKey(source) is DoorTriggerKey trigger)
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
        if (previous != current)
        {
            tracked.BeforeReport ??= previous;
            tracked.Observed = current;
        }
        if (tracked.Pending != null || tracked.BeforeReport is not DoorState before)
        {
            return;
        }
        if (before == current && tracked.ConsumedTrigger == null)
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
        if (session.RecordHeroCommand(hero, report, out var commandId))
        {
            tracked.Pending = new PendingReport(commandId, nowMs + ReportTimeoutMs, current);
            tracked.BeforeReport = null;
            tracked.ConsumedTrigger = null;
        }
    }

    private void TakeOver(Level level)
    {
        var entities = level.entities;
        if (level.map == null || entities == null || !this.initializedLevels.Add(level.HashlinkPointer))
        {
            return;
        }

        var localDoors = NativeDoor.GetDoors(level).Where(door => !store.IsReplicated(door)).ToArray();
        var localKeys = new List<Entity>();
        for (var i = 0; i < entities.length; i++)
        {
            if (entities.getDyn(i) is Entity entity && !entity.destroyed && !store.IsReplicated(entity) && NativeLoot.IsDoorKey(entity))
            {
                localKeys.Add(entity);
            }
        }
        foreach (var door in localDoors)
        {
            NativeDoor.Destroy(door);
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
