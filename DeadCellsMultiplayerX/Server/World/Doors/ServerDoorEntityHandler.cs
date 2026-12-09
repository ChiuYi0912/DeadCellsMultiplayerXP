namespace DeadCellsMultiplayerX.Server.World.Doors;

using dc;
using dc.en;
using dc.en.inter;
using dc.en.inter.door;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Doors;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Engine.Utilities;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Loot;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;

internal sealed class ServerDoorEntityHandler(ServerEntityRegistry entities, ServerDoorKeys keys, ServerLootRuntime loot,
    ServerHeroManager heroes) : IServerEntityKindHandler, IDisposable
{
    private readonly HookGroup hooks = new();
    private readonly HashSet<nint> registeredLevels = [];
    private readonly Dictionary<nint, string?> triggerOwners = [];
    private readonly Dictionary<uint, DoorTriggerKey[]> consumedByDoor = [];
    private long nextScan;

    public EntityKind Kind => EntityKind.Door;

    public void Start() => this.hooks.Subscribe(
        () => Hook_TriggeredDoor.onDistantTrigger += this.OnDistantTrigger,
        () => Hook_TriggeredDoor.onDistantTrigger -= this.OnDistantTrigger);

    public void Dispose() => this.hooks.Dispose();

    public void ScanLevels(Game? game, long nowMs)
    {
        if (game?.subLevels == null || nowMs < this.nextScan)
        {
            return;
        }
        this.nextScan = nowMs + 500;
        var levels = game.subLevels;
        for (var i = 0; i < levels.length; i++)
        {
            if (levels.getDyn(i) is not Level level || level.map == null || level.entities == null)
            {
                continue;
            }

            if (this.registeredLevels.Add(level.HashlinkPointer))
            {
                LevelUtils.CaptureSubLevelIndices(game);
                foreach (var door in NativeDoor.GetDoors(level))
                {
                    entities.Register(this.Kind, door, null, level);
                }
            }

            var natives = level.entities;
            for (var j = 0; j < natives.length; j++)
            {
                if (natives.getDyn(j) is dc.en.loot.PreciousItem item && !item.destroyed && item.initDone)
                {
                    loot.RegisterDoorKey(item);
                }
            }
        }

        foreach (var entry in entities.Entries.Where(entry => entry.Kind == this.Kind && !this.IsAlive(entry)).ToArray())
        {
            entities.Remove(entry.Native, EntityDespawnReason.Removed);
        }
    }

    public bool IsAlive(ServerEntityEntry entry)
        => entry.Native is Door { destroyed: false, _level: not null };

    public bool TryPrepareSpawn(ServerEntityEntry entry)
    {
        if (entry.Native is not Door door || !door.initDone || entry.Spawn.SubLevelIndex < 0)
        {
            return false;
        }

        entry.Spawn.EntityData = NativeDoor.Serialize(door);
        entry.SpawnSerialized = true;
        return true;
    }

    public EntityDynamic? BuildDynamic(ServerEntityEntry entry, long serverTimeMs)
        => entry.Native is Door door ? new EntityDynamic
        {
            NetId = entry.NetId,
            Kind = this.Kind,
            LevelId = entry.Spawn.LevelId,
            SubLevelIndex = entry.Spawn.SubLevelIndex,
            Door = NativeDoor.Capture(door),
            ConsumedDoorTriggers = this.consumedByDoor.GetValueOrDefault(entry.NetId),
        } : null;

    public HeroRejection ApplyReport(ServerHero actor, Level level, DoorStateReportData report)
    {
        if (!entities.TryGet(report.NetId, out var entry) || entry.Kind != this.Kind
            || entry.Native is not Door door || door.destroyed || door._level?.HashlinkPointer != level.HashlinkPointer)
        {
            return HeroRejection.NotReady;
        }

        var state = report.State;
        if (state.Broken && state.Closed)
        {
            return HeroRejection.InvalidRequest;
        }
        if (door.broken && !state.Broken)
        {
            return HeroRejection.None;
        }

        Interactive? source = null;
        if (report.ConsumedTrigger is DoorTriggerKey trigger)
        {
            source = door is TriggeredDoor ? NativeDoorTrigger.Resolve(level, trigger) : null;
            if (source == null || (this.triggerOwners.TryGetValue(source.HashlinkPointer, out var owner) && owner != actor.OwnerGuid))
            {
                return HeroRejection.InvalidRequest;
            }
            if (this.WasConsumed(report.NetId, trigger))
            {
                return HeroRejection.None;
            }
        }

        if (door is LockedDoor locked && report.Previous.Locked && !state.Locked && !state.Broken
            && locked.keyKind != null && !keys.TryConsume(actor, locked.keyKind))
        {
            return HeroRejection.ResourceAuthorityUnavailable;
        }

        var gold = door switch
        {
            MoneyDoor money when report.Previous.Closed && !state.Closed && !state.Broken => money.get_price() ?? 0,
            BankMoneyCheckDoor bank => System.Math.Clamp((long)state.Repaid - report.Previous.Repaid, 0, bank.baseMoneyValue),
            _ => 0,
        };
        if (gold > 0)
        {
            using var heroContext = HeroContextScope.Enter(level.game, actor.Hero);
            actor.Hero.tryToSubstractMoney((int)gold, default);
        }

        if (NativeDoor.Capture(door) != state)
        {
            NativeDoor.Apply(door, state);
        }
        if (source != null && report.ConsumedTrigger is DoorTriggerKey consumed)
        {
            this.RecordConsumption(report.NetId, source, consumed, actor.OwnerGuid);
            try
            {
                using var heroContext = HeroContextScope.Enter(level.game, actor.Hero);
                NativeDoorTrigger.ActivateIfReady(source, actor.Hero);
            }
            finally
            {
                NativeDoorTrigger.MarkConsumed(source);
                if (source is PressurePlate && !door._closed)
                {
                    door.applyPermanentlyOpen();
                }
            }
        }
        return HeroRejection.None;
    }

    private void OnDistantTrigger(Hook_TriggeredDoor.orig_onDistantTrigger orig, TriggeredDoor door, Interactive source, Entity by)
    {
        if (!entities.TryGetNetId(door, out var netId))
        {
            orig(door, source, by);
            return;
        }

        var key = NativeDoorTrigger.GetOneShotKey(source);
        var guestOwner = heroes.TryGet(NativeDoorTrigger.GetHero(by), out var actor) ? actor.OwnerGuid : null;
        // Repeatable inputs from guest replicas use the originating guest's door state.
        if (key == null && guestOwner != null)
        {
            return;
        }

        if (key is DoorTriggerKey trigger && this.WasConsumed(netId, trigger))
        {
            return;
        }

        orig(door, source, by);
        if (source != null && key is DoorTriggerKey consumed)
        {
            this.RecordConsumption(netId, source, consumed, guestOwner);
        }
    }

    private bool WasConsumed(uint netId, DoorTriggerKey trigger)
        => this.consumedByDoor.GetValueOrDefault(netId)?.Contains(trigger) == true;

    private void RecordConsumption(uint netId, Interactive source, DoorTriggerKey trigger, string? owner)
    {
        this.triggerOwners.TryAdd(source.HashlinkPointer, owner);
        this.consumedByDoor[netId] = [.. this.consumedByDoor.GetValueOrDefault(netId) ?? [], trigger];
    }
}
