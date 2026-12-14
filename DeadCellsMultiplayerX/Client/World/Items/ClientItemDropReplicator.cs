namespace DeadCellsMultiplayerX.Client.World.Items;

using System.Diagnostics.CodeAnalysis;
using dc.en.inter;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.World.Entities;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Gameplay.Items;
using DeadCellsMultiplayerX.Gameplay.Levels;
using HaxeProxy.Runtime;
using MessagePack;

/// <summary>Replicates server-owned drops and delivers pickup awards to the local hero.</summary>
internal sealed class ClientItemDropReplicator : IClientEntityKindHandler, IDisposable
{
    private readonly GuestGameSession session;
    private readonly LocalHeroItemDropPickup localPickup = new();
    private readonly ClientItemDropPickupInteraction pickupInteraction;

    public ClientItemDropReplicator(GuestGameSession session, ClientEntityStore store)
    {
        this.session = session;
        this.Lookup = new ClientItemDropLookup(store);
        this.pickupInteraction = new(session, this.Lookup, this.localPickup);
    }

    public EntityKind Kind => EntityKind.ItemDrop;
    public IClientItemDropLookup Lookup { get; }
    public long AppliedAward { get; private set; }

    public void Start()
    {
        this.localPickup.RegisterHooks();
        this.pickupInteraction.RegisterHooks();
    }

    bool IClientEntityKindHandler.TryCreate(EntitySpawn spawn, [NotNullWhen(true)] out HaxeProxyBase? native)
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
        var data = MessagePackSerializer.Deserialize<ItemDropSpawnData>(spawn.EntityData);
        if (data == null)
        {
            return false;
        }

        native = EquipmentDrops.Create(level, data);
        return native != null;
    }


    void IClientEntityKindHandler.Despawn(uint netId, HaxeProxyBase? native, EntityDespawnReason reason)
    {
        this.pickupInteraction.OnDropDespawned(netId);
        if (native is ItemDrop { destroyed: false } drop)
        {
            drop.destroy();
        }
    }

    public void OnWorldFrame(WorldFrame frame, Func<uint, bool> tryRecreate)
    {
        this.pickupInteraction.ForgetClosedMenu();
        var itemDropAwardsDoesNotMatch = frame.ItemDropAwards is not { Count: > 0 };
        if (itemDropAwardsDoesNotMatch || GuestGameSession.Game?.hero is not { destroyed: false, initDone: true } hero)
        {
            return;
        }

        foreach (var award in frame.ItemDropAwards)
        {
            if (award == null || award.Id <= this.AppliedAward || award.Reward?.Item == null
                || !string.Equals(award.WinnerGuid, this.session.LocalGuid, StringComparison.Ordinal))
            {
                continue;
            }

            var reward = award.Reward;
            this.Lookup.TryGetDrop(reward.NetId, out var drop);
            if (!this.localPickup.TryReplayPickup(hero, drop, reward.Item, reward.Slot))
            {
                break;
            }
            this.AppliedAward = award.Id;
        }
    }

    public void OnEpochReset()
    {
        this.pickupInteraction.ResetPickupState();
        this.AppliedAward = 0;
    }

    public void Dispose()
    {
        this.localPickup.Dispose();
        this.pickupInteraction.Dispose();
    }
}
