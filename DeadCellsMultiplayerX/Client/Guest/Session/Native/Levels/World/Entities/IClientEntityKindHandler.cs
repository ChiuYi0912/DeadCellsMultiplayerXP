namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Entities;

using System.Diagnostics.CodeAnalysis;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.EntityEvents;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using HaxeProxy.Runtime;

internal interface IClientEntityKindHandler
{
    public EntityKind Kind { get; }
    public bool ShouldTrack(EntitySpawn spawn) => true;

    public bool TryCreate(EntitySpawn spawn, [NotNullWhen(true)] out HaxeProxyBase? native);

    public void OnCreated(EntitySpawn spawn, HaxeProxyBase native) { }

    public void Despawn(uint netId, HaxeProxyBase? native, EntityDespawnReason reason);

    public void OnWorldFrame(WorldFrame frame, Func<uint, bool> tryRecreate) { }

    public void Tick(long nowMs) { }

    public void OnEntityEvent(EntityEvent evt) { }

    public void OnEpochReset() { }
}
