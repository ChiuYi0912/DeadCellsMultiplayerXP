namespace DeadCellsMultiplayerX.Server.World.Replication.Frames;

using DeadCellsMultiplayerX.Contracts.HeroMessages;


internal interface IServerHeroFrameSource
{
    public void SyncEquipment();

    public List<HeroEventMessage> PeekHeroEvents();

    public Dictionary<string, long> SnapshotMobDamageCommands();

    public void CommitHeroEvents(int count);
}
