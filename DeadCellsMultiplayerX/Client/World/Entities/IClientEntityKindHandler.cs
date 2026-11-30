namespace DeadCellsMultiplayerX.Client.World.Entities;

using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.EntityEvents;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using HaxeProxy.Runtime;
using System.Diagnostics.CodeAnalysis;

internal interface IClientEntityKindHandler
{
    public EntityKind Kind { get; }

    public bool TryCreate(EntitySpawn spawn, [NotNullWhen(true)] out HaxeProxyBase? native);

    public void OnCreated(EntitySpawn spawn, HaxeProxyBase native);

    public void Despawn(uint netId, HaxeProxyBase? native, EntityDespawnReason reason);

    public void OnWorldFrame(WorldFrame frame, Func<uint, bool> tryRecreate) { }

    public void Tick(long nowMs) { }

    public void OnEntityEvent(EntityEvent evt) { }

    public void OnEpochReset() { }
}
