namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Entities;

using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;

internal sealed class ClientEntityRecord
{
    public required EntitySpawn Spawn { get; init; }

    public nint NativePointer { get; internal set; }

    public uint NetId => this.Spawn.NetId;

    public EntityKind Kind => this.Spawn.Kind;

    public bool Created => this.NativePointer != 0;

    public LevelKey LevelKey => new(this.Spawn.LevelId, this.Spawn.SubLevelIndex);
}
