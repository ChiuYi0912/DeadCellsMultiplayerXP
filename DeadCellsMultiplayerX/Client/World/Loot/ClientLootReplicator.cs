namespace DeadCellsMultiplayerX.Client.World.Loot;

using System.Diagnostics.CodeAnalysis;
using dc;
using dc.en;
using dc.en.inter;
using dc.en.loot;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.World.Entities;
using DeadCellsMultiplayerX.Client.World.Frames;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Adapters.Loot;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Engine.Utilities;
using HaxeProxy.Runtime;
using MessagePack;
using Serilog;
using NativePickup = dc.en.Loot;
using NativeGoldNugget = dc.en.inter.GoldNugget;

internal sealed partial class ClientLootReplicator(
    GuestGameSession session, ClientEntityStore store, WorldFrameHistory history)
    : IClientEntityKindHandler, IDisposable
{
    private const long RetryMs = 750;
    private static readonly ILogger Logger = Log.ForContext<ClientLootReplicator>();
    private readonly HookGroup hooks = new();
    private readonly GuestGameSession session = session;
    private readonly ClientEntityStore store = store;
    private readonly WorldFrameHistory history = history;
    private readonly Dictionary<uint, long> nextRequest = [];
    private readonly HashSet<GoldNuggetPosition> removedGoldNuggets = [];
    private readonly Dictionary<GoldNuggetPosition, long> nextGoldRequest = [];
    private (nint Cell, nint Hero)? confirmedCellPickup;
    private int awardEpoch = -1;
    public long AppliedAward { get; private set; }

    public EntityKind Kind => EntityKind.Loot;

    public void Start()
    {
        this.hooks.Subscribe(
            () => Hook_ItemDrop.onActivate += this.Hook_ItemDrop_onActivate,
            () => Hook_ItemDrop.onActivate -= this.Hook_ItemDrop_onActivate
        );
        this.RegisterMagnetHooks();
    }

    public bool TryCreate(EntitySpawn spawn, [NotNullWhen(true)] out HaxeProxyBase? native)
    {
        native = null;
        var level = LevelUtils.ResolveLevel(GuestGameSession.Game, spawn.LevelId, spawn.SubLevelIndex);
        if (level == null || spawn.EntityData is not { Length: > 0 })
        {
            return false;
        }
        if (MessagePackSerializer.Deserialize<LootSpawnData>(spawn.EntityData) is not { } data
            || NativeLoot.Create(level, data) is not { } entity)
        {
            return false;
        }
        NativeLoot.DisableEntityPickup(entity);
        if (entity is NativePickup pickup)
        {
            pickup.lifeTimer = 0;
        }
        native = entity;
        return true;
    }

    public void OnCreated(EntitySpawn spawn, HaxeProxyBase native)
    {
        if (native is NativePickup loot)
        {
            this.visuals.Add(spawn.NetId, new LootVisual(loot is GenericCell cell ? cell.scale : 1));
        }
    }

    public void Despawn(uint netId, HaxeProxyBase? native, EntityDespawnReason reason)
    {
        this.nextRequest.Remove(netId);
        this.visuals.Remove(netId);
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
            var level = LevelUtils.ResolveLevel(GuestGameSession.Game, source.LevelId, source.SubLevelIndex);
            if (level != null && NativeLoot.FindGoldNugget(level, source.Cx, source.Cy) is { } nugget)
            {
                nugget.destroy();
                this.removedGoldNuggets.Add(source);
                this.nextGoldRequest.Remove(source);
            }
        }
        foreach (var state in frame.Entities)
        {
            if (state.Kind != EntityKind.Loot || state.Pos is not { } pos)
            {
                continue;
            }
            if (this.store.Get(state.NetId) is Entity { destroyed: true })
            {
                _ = tryRecreate(state.NetId);
            }
            if (this.store.Get(state.NetId) is Entity { destroyed: false } entity)
            {
                if (entity is NativePickup loot && this.visuals.TryGetValue(state.NetId, out var visual))
                {
                    this.SyncMagnetState(loot, visual, state.LootMagnet, pos);
                }
                else
                {
                    SetPose(entity, pos);
                }
            }
        }

        this.GrantPendingLootAwards(frame);
    }

    private void GrantPendingLootAwards(WorldFrame frame)
    {
        if (frame.Epoch != this.awardEpoch)
        {
            this.awardEpoch = frame.Epoch;
            this.AppliedAward = 0;
        }
        if (frame.LootAwards is not { Count: > 0 } || GuestGameSession.Game?.hero is not { destroyed: false } hero)
        {
            return;
        }
        foreach (var award in frame.LootAwards)
        {
            if (award == null || award.Id <= this.AppliedAward
                || !string.Equals(award.WinnerGuid, this.session.LocalGuid, StringComparison.Ordinal))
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
        if (pickup.Item != null || hero._level is not { } level
            || this.store.Get(pickup.NetId) is not NativePickup { destroyed: false, initDone: true } loot
            || !ReferenceEquals(loot._level, level))
        {
            return false;
        }

        var isCell = pickup.Gold <= 0 && pickup.Cells > 0;
        var isCombo = pickup.Gold <= 0 && !isCell;
        var amount = isCell ? pickup.Cells : isCombo ? pickup.ComboGold : pickup.Gold;
        if (amount <= 0)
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

        var previousCellPickup = this.confirmedCellPickup;
        this.confirmedCellPickup = isCell ? (loot.HashlinkPointer, hero.HashlinkPointer) : null;

        loot.pickUp(hero);

        this.confirmedCellPickup = previousCellPickup;

        return true;
    }

    private static void GrantLootFromReceipt(Hero hero, LootPickedUpData pickup)
    {
        if (pickup.Item != null)
        {
            _ = new HeroInventory(hero).EquipItem(pickup.Slot, pickup.Item);
        }
        else if (pickup.Gold > 0)
        {
            hero.addMoney(pickup.Gold, default);
        }
        else if (pickup.Cells > 0)
        {
            hero.addCells(pickup.Cells, default);
        }
        else if (pickup.ComboGold > 0)
        {
            hero.addGoldCombo(pickup.ComboGold);
        }
    }

    private bool TryGetLoot(Entity entity, out uint netId)
        => this.store.TryGetNetId(entity, out netId) && this.store.GetRecord(netId)?.Kind == EntityKind.Loot;

    private void RequestPickup(Hero hero, Entity entity, uint netId)
    {
        var now = this.session.SyncedTimeMs;
        if (ReferenceEquals(hero, GuestGameSession.Game?.hero)
            && this.nextRequest.GetValueOrDefault(netId) <= now
            && NativeLoot.IsInPickupRange(entity, hero)
            && this.session.RecordHeroCommand(hero, new LootPickupData { NetId = netId }))
        {
            this.nextRequest[netId] = now + RetryMs;
        }
    }

    public void RequestGoldNugget(NativeGoldNugget nugget)
    {
        if (GuestGameSession.Game?.hero is not { } hero || !NativeLoot.IsInPickupRange(nugget, hero))
        {
            return;
        }
        var level = LevelUtils.KeyOf(nugget._level);
        var source = new GoldNuggetPosition(level.LevelId, level.SubLevelIndex, nugget.cx, nugget.cy);
        var now = this.session.SyncedTimeMs;
        if (!this.removedGoldNuggets.Contains(source) && this.nextGoldRequest.GetValueOrDefault(source) <= now
            && this.session.RecordHeroCommand(hero, new GoldNuggetRequestData { Cx = source.Cx, Cy = source.Cy }))
        {
            this.nextGoldRequest[source] = now + RetryMs;
        }
    }

    private void Hook_ItemDrop_onActivate(Hook_ItemDrop.orig_onActivate orig, ItemDrop self, Hero by, bool lp)
    {
        if (!this.TryGetLoot(self, out var netId))
        {
            orig(self, by, lp);
        }
        else if (!self.pickLocked && lp == self.longPressPickup && self.item.isUsefulFor(by))
        {
            this.RequestPickup(by, self, netId);
        }
    }

    public void OnEpochReset()
    {
        this.nextRequest.Clear();
        this.removedGoldNuggets.Clear();
        this.nextGoldRequest.Clear();
        this.visuals.Clear();
    }

    public void Dispose() => this.hooks.Dispose();
}
