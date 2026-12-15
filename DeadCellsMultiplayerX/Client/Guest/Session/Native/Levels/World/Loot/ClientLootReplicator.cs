namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Loot;

using System.Diagnostics.CodeAnalysis;
using dc.en.loot;
using dc.en;
using dc.tool;
using dc;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Entities;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Frames;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Gameplay.Loot;
using HaxeProxy.Runtime;
using MessagePack;
using ModCore.Utilities;
using NativePickup = dc.en.Loot;

internal sealed class ClientLootReplicator
(string localGuid, ClientEntityStore store, WorldFrameHistory history, GoldNuggets gold)
: IClientEntityKindHandler, IDisposable
{
    private readonly ClientLootMagnet magnet = new(localGuid, store, history);
    private int awardEpoch = -1;
    public long AppliedAward { get; private set; }

    public EntityKind Kind => EntityKind.Loot;

    public void Tick(long nowMs) => this.magnet.Tick(nowMs);

    public bool TryCreate(EntitySpawn spawn, [NotNullWhen(true)] out HaxeProxyBase? native)
    {
        native = null;
        var level = GameLevels.ResolveLevel(dc.pr.Game.Class.ME, spawn.LevelId, spawn.SubLevelIndex);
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
        gold.ReadFrame(frame);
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
        if (lootAwardsDoesNotMatch || dc.pr.Game.Class.ME?.hero is not { destroyed: false } hero)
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
                || !string.Equals(award.WinnerGuid, localGuid, StringComparison.Ordinal);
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

    public void OnEpochReset() => this.magnet.Reset();

    public void Dispose() => this.magnet.Dispose();
}
