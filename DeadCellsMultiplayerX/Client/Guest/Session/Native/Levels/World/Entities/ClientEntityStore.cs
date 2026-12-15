namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Entities;

using DeadCellsMultiplayerX.Contracts.Snapshots;
using Hashlink;
using HaxeProxy.Runtime;

internal sealed class ClientEntityStore
{
    private readonly Dictionary<uint, ClientEntityRecord> byId = [];
    private readonly Dictionary<nint, (uint NetId, HaxeProxyBase Native)> byPointer = [];

    public IEnumerable<ClientEntityRecord> Records
        => this.byId.Values;

    public ClientEntityRecord? GetRecord(uint netId)
        => this.byId.GetValueOrDefault(netId);

    public HaxeProxyBase? Get(uint netId)
        => this.GetByPointer(this.GetRecord(netId)?.NativePointer ?? 0);

    public HaxeProxyBase? GetByPointer(nint pointer)
        => this.byPointer.TryGetValue(pointer, out var binding) ? binding.Native : null;

    public bool TryGetNetId(IHashlinkPointer? native, out uint netId)
    {
        if (this.byPointer.TryGetValue(native?.HashlinkPointer ?? 0, out var binding))
        {
            netId = binding.NetId;
            return true;
        }
        netId = 0;
        return false;
    }

    public bool IsReplicated(IHashlinkPointer? native) => this.TryGetNetId(native, out _);

    internal ClientEntityRecord Track(EntitySpawn spawn)
    {
        if (!this.byId.TryGetValue(spawn.NetId, out var record))
        {
            record = new ClientEntityRecord { Spawn = spawn };
            this.byId.Add(spawn.NetId, record);
        }
        return record;
    }

    internal bool Contains(ClientEntityRecord record)
        => ReferenceEquals(this.GetRecord(record.NetId), record);

    internal bool TryBind(ClientEntityRecord record, HaxeProxyBase native)
    {
        var pointer = native.HashlinkPointer;
        var cannotBind = pointer == 0 || !this.Contains(record) || record.Created
            || !this.byPointer.TryAdd(pointer, (record.NetId, native));
        if (cannotBind)
        {
            return false;
        }
        record.NativePointer = pointer;
        return true;
    }

    internal HaxeProxyBase? Unbind(ClientEntityRecord record)
    {
        var pointer = record.NativePointer;
        record.NativePointer = 0;
        return this.byPointer.Remove(pointer, out var binding) ? binding.Native : null;
    }

    internal (ClientEntityRecord Record, HaxeProxyBase? Native)? Remove(uint netId)
        => this.byId.Remove(netId, out var record) ? (record, this.Unbind(record)) : null;
}
