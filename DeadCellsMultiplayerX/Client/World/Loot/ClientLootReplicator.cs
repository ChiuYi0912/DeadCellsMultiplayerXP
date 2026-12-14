namespace DeadCellsMultiplayerX.Client.World.Loot;

using System.Diagnostics.CodeAnalysis;
using dc;
using dc.en;
using dc.en.loot;
using dc.tool;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.World.Entities;
using DeadCellsMultiplayerX.Client.World.Frames;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Gameplay.Loot;
using HaxeProxy.Runtime;
using MessagePack;
using ModCore.Utilities;
using NativeGoldNugget = dc.en.inter.GoldNugget;
using NativePickup = dc.en.Loot;

internal sealed class ClientLootReplicator
(GuestGameSession session, ClientEntityStore store, WorldFrameHistory history)
: IClientEntityKindHandler, IDisposable
{
    private const long RetryMs = 750;
    private readonly HookGroup hooks = new();
    private readonly ClientLootMagnet magnet = new(session.LocalGuid, store, history);
    private readonly HashSet<GoldNuggetPosition> removedGoldNuggets = [];
    private readonly Dictionary<GoldNuggetPosition, long> nextGoldRequest = [];
    private int awardEpoch = -1;
    public long AppliedAward { get; private set; }

    public EntityKind Kind => EntityKind.Loot;

    public void Start() => this.magnet.RegisterHooks(this.hooks);

    public void Tick(long nowMs) => this.magnet.Tick(nowMs);

    public bool TryCreate(EntitySpawn spawn, [NotNullWhen(true)] out HaxeProxyBase? native)
    {
        native = null;
        var level = GameLevels.ResolveLevel(GuestGameSession.Game, spawn.LevelId, spawn.SubLevelIndex);
        if (level == null)
        {
            return false;
        }

        var entityDataDoesNotMatch = spawn.EntityData is not { Length: > 0 };
        if (entityDataDoesNotMatch)
        {
            return false;
        }
        var data = MessagePackSerializer.Deserialize<LootSpawnData>(spawn.EntityData);
        if (data == null)
        {
            return false;
        }
        var entity = LootSpawns.Create(level, data);
        if (entity == null)
        {
            return false;
        }
        if (entity is NativePickup pickup && LootRules.IsResource(pickup))
        {
            LootRules.DisableEntityPickup(pickup);
            pickup.lifeTimer = 0;
        }
        native = entity;
        return true;
    }

    public void OnCreated(EntitySpawn spawn, HaxeProxyBase native)
    {
        if (native is NativePickup loot && LootRules.IsResource(loot))
        {
            this.magnet.Track(spawn.NetId, loot);
        }
    }

    public void Despawn(uint netId, HaxeProxyBase? native, EntityDespawnReason reason)
    {
        this.magnet.Forget(netId);
        if (native is Entity { destroyed: false } entity)
        {
            entity.destroy();
        }
    }

    public void OnWorldFrame(WorldFrame frame, Func<uint, bool> tryRecreate)
    {
        foreach (var source in frame.BrokenGoldNuggets ?? [])
        {
            if (this.removedGoldNuggets.Contains(source))
            {
                continue;
            }
            var level = GameLevels.ResolveLevel(GuestGameSession.Game, source.LevelId, source.SubLevelIndex);
            var nugget = level == null ? null : LootRules.FindGoldNugget(level, source.Cx, source.Cy);
            if (nugget != null)
            {
                nugget.destroy();
                this.removedGoldNuggets.Add(source);
                this.nextGoldRequest.Remove(source);
            }
        }
        this.magnet.ReadFrame(frame, tryRecreate);
        this.GrantPendingLootAwards(frame);
    }

    private void GrantPendingLootAwards(WorldFrame frame)
    {
        var frameEpochDiffersFromAwardEpoch = frame.Epoch != this.awardEpoch;
        if (frameEpochDiffersFromAwardEpoch)
        {
            this.awardEpoch = frame.Epoch;
            this.AppliedAward = 0;
        }
        var lootAwardsDoesNotMatch = frame.LootAwards is not { Count: > 0 };
        if (lootAwardsDoesNotMatch || GuestGameSession.Game?.hero is not { destroyed: false } hero)
        {
            return;
        }
        foreach (var award in frame.LootAwards)
        {
            if (award == null)
            {
                continue;
            }

            var idAtMostAppliedAwardOrNotWinnerGuidMatchesLocalGuid = award.Id <= this.AppliedAward
                || !string.Equals(award.WinnerGuid, session.LocalGuid, StringComparison.Ordinal);
            if (idAtMostAppliedAwardOrNotWinnerGuidMatchesLocalGuid)
            {
                continue;
            }

            if (!this.TryPickUpNativeLoot(hero, award.Reward))
            {
                GrantLootFromReceipt(hero, award.Reward);
            }

            this.AppliedAward = award.Id;
        }
    }

    private bool TryPickUpNativeLoot(Hero hero, LootPickedUpData pickup)
    {
        var level = hero._level;
        var levelIsMissingNow = level == null;
        if (levelIsMissingNow
            || store.Get(pickup.NetId) is not NativePickup { destroyed: false, initDone: true } loot
            || !ReferenceEquals(loot._level, level))
        {
            return false;
        }

        var lootAndKeyDeltaIsPositive = loot is PreciousItem && pickup.KeyDelta > 0;
        if (lootAndKeyDeltaIsPositive)
        {
            this.magnet.PlayConfirmedPickup(loot, hero);
            return true;
        }

        var isCell = pickup.Gold <= 0 && pickup.Cells > 0;
        var isCombo = pickup.Gold <= 0 && !isCell;
        var amount = isCell ? pickup.Cells : isCombo ? pickup.ComboGold : pickup.Gold;
        var amountIsNonpositive = amount <= 0;
        if (amountIsNonpositive)
        {
            return false;
        }
        switch (loot)
        {
            case GoldOre gold when !isCell:
                gold.value = amount;
                gold.fromCombo = isCombo;
                break;
            case Gem gem when !isCell:
                gem.value = amount;
                gem.fromCombo = isCombo;
                break;
            case GenericCell cell when isCell:
                cell.value = amount;
                cell.magnetedTo = hero;
                break;
            default:
                return false;
        }

        this.magnet.PlayConfirmedPickup(loot, hero);
        return true;
    }

    private static void GrantLootFromReceipt(Hero hero, LootPickedUpData pickup)
    {
        var goldIsPositive = pickup.Gold > 0;
        if (goldIsPositive)
        {
            hero.addMoney(pickup.Gold, default);
        }
        else
        {
            var cellsIsPositive = pickup.Cells > 0;
            if (cellsIsPositive)
            {
                hero.addCells(pickup.Cells, default);
            }
            else
            {
                var comboGoldIsPositive = pickup.ComboGold > 0;
                if (comboGoldIsPositive)
                {
                    hero.addGoldCombo(pickup.ComboGold);
                }
            }
        }
        if (pickup.KeyId != null)
        {
            var keyDeltaIsPositiveNow = pickup.KeyDelta > 0;
            if (keyDeltaIsPositiveNow)
            {
                var key = pickup.KeyId.AsHaxeString();
                for (var count = 0; count < pickup.KeyDelta; count++)
                {
                    hero.inventory.add(InventItem.Class.fromItem(key, null));
                }
                hero.hudUpdateKeyStock();
            }
        }
    }

    public void RequestGoldNugget(NativeGoldNugget nugget)
    {
        var hero = GuestGameSession.Game?.hero;
        if (hero == null || !LootRules.IsInPickupRange(nugget, hero))
        {
            return;
        }
        var level = GameLevels.KeyOf(nugget._level);
        var source = new GoldNuggetPosition(level.LevelId, level.SubLevelIndex, nugget.cx, nugget.cy);
        var now = session.SyncedTimeMs;
        var queuedGoldNuggetRequest = !this.removedGoldNuggets.Contains(source) && this.nextGoldRequest.GetValueOrDefault(source) <= now
            && session.RecordHeroCommand(hero, new GoldNuggetRequestData { Cx = source.Cx, Cy = source.Cy });
        if (queuedGoldNuggetRequest)
        {
            this.nextGoldRequest[source] = now + RetryMs;
        }
    }

    public void OnEpochReset()
    {
        this.removedGoldNuggets.Clear();
        this.nextGoldRequest.Clear();
        this.magnet.Reset();
    }

    public void Dispose() => this.hooks.Dispose();
}
