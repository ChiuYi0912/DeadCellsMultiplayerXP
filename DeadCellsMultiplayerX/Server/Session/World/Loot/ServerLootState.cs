namespace DeadCellsMultiplayerX.Server.Session.World.Loot;

using dc.en;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Server.Session.World.Heroes;

internal sealed class ServerLootState(LootSpawnData spawn, bool maySplit)
{
    public LootSpawnData Spawn { get; } = spawn;
    public bool MaySplit { get; } = maySplit;
    public ServerLootMagnetAssignment? Assignment { get; private set; }
    public uint Revision { get; private set; }
    public long RetryAtMs { get; set; }

    public void Assign(ServerHero target)
        => this.Assignment = new ServerLootMagnetAssignment(target, target.Hero, ++this.Revision);

    public void Release()
        => this.Assignment = null;
}

internal sealed record ServerLootMagnetAssignment(ServerHero Target, Hero Body, uint Revision)
{
    public bool Published { get; set; }
    public bool Arrived { get; set; }
}
