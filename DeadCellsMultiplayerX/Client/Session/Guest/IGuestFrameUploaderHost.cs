namespace DeadCellsMultiplayerX.Client.Session.Guest;

using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;

/// <summary>客机帧上传使用的身份、同步状态、待确认命令与发送操作。</summary>
internal interface IGuestFrameUploaderHost
{
    string LocalGuid { get; }
    long SyncedTimeMs { get; }
    bool CanUploadFrames { get; }
    long AppliedLootAward { get; }
    long AppliedItemDropAward { get; }
    IReadOnlyList<HeroCommandMessage> GetPendingCommands(long nowMs);
    Task UploadClientFrameAsync(ClientWorldFrame frame);
}
