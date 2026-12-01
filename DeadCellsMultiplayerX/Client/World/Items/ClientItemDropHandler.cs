namespace DeadCellsMultiplayerX.Client.World.Items;

using System.Diagnostics.CodeAnalysis;
using dc.en.inter;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.World.Entities;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Engine.Utilities;
using HaxeProxy.Runtime;
using MessagePack;

internal sealed partial class ClientItemDropHandler(GuestGameSession session, ClientEntityStore store)
    : IClientEntityKindHandler, IClientItemDropLookup, IDisposable
{
    private readonly HookGroup hooks = new();
    private readonly Dictionary<uint, long> nextRequest = [];

    public EntityKind Kind => EntityKind.ItemDrop;
    public long AppliedAward { get; private set; }

    public bool TryGetDrop(uint netId, [NotNullWhen(true)] out ItemDrop? drop)
    {
        drop = store.GetRecord(netId) is { Kind: EntityKind.ItemDrop } record
            ? store.GetByPointer(record.NativePointer) as ItemDrop
            : null;
        if (drop is { destroyed: false })
        {
            return true;
        }
        drop = null;
        return false;
    }

    public bool TryGetNetId(ItemDrop drop, out uint netId)
    {
        if (store.TryGetNetId(drop, out netId) && store.GetRecord(netId)?.Kind == this.Kind && !drop.destroyed)
        {
            return true;
        }
        netId = 0;
        return false;
    }

    public void Start() => this.RegisterPickupHooks();

    bool IClientEntityKindHandler.TryCreate(EntitySpawn spawn, [NotNullWhen(true)] out HaxeProxyBase? native)
    {
        native = null;
        var level = LevelUtils.ResolveLevel(GuestGameSession.Game, spawn.LevelId, spawn.SubLevelIndex);
        if (level == null || spawn.EntityData is not { Length: > 0 }
            || MessagePackSerializer.Deserialize<ItemDropSpawnData>(spawn.EntityData) is not { } data)
        {
            return false;
        }

        native = NativeItemDrop.Create(level, data);
        return native != null;
    }

    public void OnCreated(EntitySpawn spawn, HaxeProxyBase native) { }

    void IClientEntityKindHandler.Despawn(uint netId, HaxeProxyBase? native, EntityDespawnReason reason)
    {
        if (this.pickupMenu?.NetId == netId)
        {
            this.ClosePickupMenu();
        }
        this.nextRequest.Remove(netId);
        if (native is ItemDrop { destroyed: false } drop)
        {
            drop.destroy();
        }
    }

    public void OnWorldFrame(WorldFrame frame, Func<uint, bool> tryRecreate)
    {
        if (this.pickupMenu is { Menu.destroyed: true })
        {
            this.pickupMenu = null;
        }
        if (frame.ItemDropAwards is not { Count: > 0 } || GuestGameSession.Game?.hero is not { destroyed: false } hero)
        {
            return;
        }

        foreach (var award in frame.ItemDropAwards)
        {
            if (award == null || award.Id <= this.AppliedAward || award.Reward?.Item == null
                || !string.Equals(award.WinnerGuid, session.LocalGuid, StringComparison.Ordinal))
            {
                continue;
            }

            _ = new HeroInventory(hero).EquipItem(award.Reward.Slot, award.Reward.Item);
            this.AppliedAward = award.Id;
        }
    }

    public void OnEpochReset()
    {
        this.ClosePickupMenu();
        this.nextRequest.Clear();
        this.AppliedAward = 0;
    }

    public void Dispose()
    {
        this.ClosePickupMenu();
        this.hooks.Dispose();
    }
}
