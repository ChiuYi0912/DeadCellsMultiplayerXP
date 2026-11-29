namespace DeadCellsMultiplayerX.Server.World.Replication.Frames;

using DeadCellsMultiplayerX.Contracts.HeroMessages;

/// <summary>组帧所需的 Hero 装备同步与动作结果来源；读取成功后再提交消费。</summary>
internal interface IServerHeroFrameSource
{
    public void SyncEquipment();

    public List<HeroEventMessage> PeekHeroEvents();

    public void CommitHeroEvents(int count);
}
