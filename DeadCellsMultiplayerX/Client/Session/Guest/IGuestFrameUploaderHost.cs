namespace DeadCellsMultiplayerX.Client.Session.Guest;

using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;

/// <summary>客机帧上传使用的身份、同步状态、装备依赖与发送操作。</summary>
internal interface IGuestFrameUploaderHost
{
    string LocalGuid { get; }
    long SyncedTimeMs { get; }
    bool CanUploadFrames { get; }
    int GetHeroGeneration(dc.en.Hero hero);
    HeroCommandMessage? RetainRequiredLoadout(HeroSpawn spawn, int generation, long nowMs);
    long AppliedLootAward { get; }
    long AppliedItemDropAward { get; }
    Task UploadClientFrameAsync(ClientWorldFrame frame);
}
