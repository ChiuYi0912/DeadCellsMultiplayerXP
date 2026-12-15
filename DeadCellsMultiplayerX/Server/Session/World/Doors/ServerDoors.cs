namespace DeadCellsMultiplayerX.Server.Session.World.Doors;

using dc;
using DeadCellsMultiplayerX.Server.Session.Native.Levels;
using dc.en;
using dc.en.inter;
using dc.en.inter.door;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Doors;
using DeadCellsMultiplayerX.Gameplay.Heroes;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Server.Session.World.Heroes;
using DeadCellsMultiplayerX.Server.Session.World.Loot;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Entities;

internal sealed class ServerDoors : IEntitySnapshotSource, IDisposable
{
    private readonly ServerEntityRegistry entities;
    private readonly ServerDoorKeys keys;
    private readonly LootPickup loot;
    private readonly ServerHeroRoster heroes;
    private readonly HookGroup hooks = new();
    private readonly HashSet<nint> registeredLevels = [];
    private readonly Dictionary<nint, string?> triggerOwners = [];
    private readonly Dictionary<uint, DoorTriggerKey[]> consumedByDoor = [];
    private long nextScan;

    public EntityKind Kind => EntityKind.Door;

    internal ServerDoors(ServerEntityRegistry entities, ServerDoorKeys keys, LootPickup loot, ServerHeroRoster heroes)
    {
        this.entities = entities;
        this.keys = keys;
        this.loot = loot;
        this.heroes = heroes;
        this.hooks.Subscribe(
            () => Hook_TriggeredDoor.onDistantTrigger += this.OnDistantTrigger,
            () => Hook_TriggeredDoor.onDistantTrigger -= this.OnDistantTrigger);
    }

    public void Dispose() => this.hooks.Dispose();

    public void ScanLevels(Game? game, long nowMs)
    {
        var gameSubLevelsIsMissingOrNowMsBelowNextScan = game?.subLevels == null || nowMs < this.nextScan;
        if (gameSubLevelsIsMissingOrNowMsBelowNextScan)
        {
            return;
        }
        this.nextScan = nowMs + 500;
        foreach (var level in GameLevels.Loaded(game))
        {
            var mapIsMissingOrEntitiesIsMissing = level.map == null || level.entities == null;
            if (mapIsMissingOrEntitiesIsMissing)
            {
                continue;
            }

            if (this.registeredLevels.Add(level.HashlinkPointer))
            {
                foreach (var door in DoorReplication.GetDoors(level))
                {
                    this.entities.Register(this.Kind, door, null, level);
                }
            }

            foreach (var item in level.Active<dc.en.loot.PreciousItem>())
            {
                if (item.initDone)
                {
                    this.loot.RegisterDoorKey(item);
                }
            }
        }

        foreach (var entry in this.entities.Entries.Where(entry => entry.Kind == this.Kind && !this.IsAlive(entry)).ToArray())
        {
            this.entities.Remove(entry.Native, EntityDespawnReason.Removed);
        }
    }

    public bool IsAlive(ServerEntityEntry entry)
        => entry.Native is Door { destroyed: false, _level: not null };

    public bool TryPrepareSpawn(ServerEntityEntry entry)
    {
        if (entry.Native is not Door door)
        {
            return false;
        }

        var notInitDoneOrSubLevelIndexIsNegative = !door.initDone || entry.Spawn.SubLevelIndex < 0;
        if (notInitDoneOrSubLevelIndexIsNegative)
        {
            return false;
        }

        entry.Spawn.EntityData = DoorReplication.Serialize(door);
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
            Door = DoorReplication.Capture(door),
            ConsumedDoorTriggers = this.consumedByDoor.GetValueOrDefault(entry.NetId),
        } : null;

    public HeroRejection ApplyReport(ServerHero actor, Level level, DoorStateReportData report)
    {
        if (!this.entities.TryGet(report.NetId, out var entry) || entry.Kind != this.Kind
            || entry.Native is not Door door)
        {
            return HeroRejection.NotReady;
        }

        var isDoorOutsideActiveLevel = door.destroyed || door._level?.HashlinkPointer != level.HashlinkPointer;
        if (isDoorOutsideActiveLevel)
        {
            return HeroRejection.NotReady;
        }

        var state = report.State;
        var brokenAndClosed = state.Broken && state.Closed;
        if (brokenAndClosed)
        {
            return HeroRejection.InvalidRequest;
        }
        var brokenAndNotBroken = door.broken && !state.Broken;
        if (brokenAndNotBroken)
        {
            return HeroRejection.None;
        }

        Interactive? source = null;
        if (report.ConsumedTrigger is DoorTriggerKey trigger)
        {
            source = door is TriggeredDoor ? DoorTriggers.Resolve(level, trigger) : null;
            var sourceIsMissingOrTriggerOwners = source == null || (this.triggerOwners.TryGetValue(source.HashlinkPointer, out var owner) && owner != actor.OwnerGuid);
            if (sourceIsMissingOrTriggerOwners)
            {
                return HeroRejection.InvalidRequest;
            }
            if (this.WasConsumed(report.NetId, trigger))
            {
                return HeroRejection.None;
            }
        }

        var isLockedDoorOpening = door is LockedDoor locked && report.Previous.Locked && !state.Locked && !state.Broken
            && locked.keyKind != null && !this.keys.TryConsume(actor, locked.keyKind);
        if (isLockedDoorOpening)
        {
            return HeroRejection.ResourceAuthorityUnavailable;
        }

        var gold = door switch
        {
            MoneyDoor money when report.Previous.Closed && !state.Closed && !state.Broken => money.get_price() ?? 0,
            BankMoneyCheckDoor bank => System.Math.Clamp((long)state.Repaid - report.Previous.Repaid, 0, bank.baseMoneyValue),
            _ => 0,
        };
        var goldIsPositive = gold > 0;
        if (goldIsPositive)
        {
            using var heroContext = HeroContextScope.Enter(level.game, actor.Hero);
            actor.Hero.tryToSubstractMoney((int)gold, default);
        }

        var captureDiffersFromState = DoorReplication.Capture(door) != state;
        if (captureDiffersFromState)
        {
            DoorReplication.RestoreState(door, state);
        }
        if (source != null && report.ConsumedTrigger is DoorTriggerKey consumed)
        {
            this.RecordConsumption(report.NetId, source, consumed, actor.OwnerGuid);
            try
            {
                using var heroContext = HeroContextScope.Enter(level.game, actor.Hero);
                DoorTriggers.ActivateIfReady(source, actor.Hero);
            }
            finally
            {
                DoorTriggers.MarkConsumed(source);
                var sourceAndNotClosed = source is PressurePlate && !door._closed;
                if (sourceAndNotClosed)
                {
                    door.applyPermanentlyOpen();
                }
            }
        }
        return HeroRejection.None;
    }

    private void OnDistantTrigger(Hook_TriggeredDoor.orig_onDistantTrigger orig, TriggeredDoor door, Interactive source, Entity by)
    {
        if (!this.entities.TryGetNetId(door, out var netId))
        {
            orig(door, source, by);
            return;
        }

        var key = DoorTriggers.GetOneShotKey(source);
        var guestOwner = this.heroes.TryGet(DoorTriggers.GetHero(by), out var actor) ? actor.OwnerGuid : null;
        // Repeatable inputs from guest replicas use the originating guest's door state.
        var keyIsMissingAndHasGuestOwner = key == null && guestOwner != null;
        if (keyIsMissingAndHasGuestOwner)
        {
            return;
        }

        var hasTriggerAndWasConsumed = key is DoorTriggerKey trigger && this.WasConsumed(netId, trigger);
        if (hasTriggerAndWasConsumed)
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
