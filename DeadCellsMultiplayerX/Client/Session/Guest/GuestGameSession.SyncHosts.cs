namespace DeadCellsMultiplayerX.Client.Session.Guest;

using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;

internal sealed partial class GuestGameSession
{
    bool IGuestClockSyncHost.CanRequestServerTime => this.protocolValidated && !this.IsDisposed;

    SynchronizationContext IGuestClockSyncHost.GameContext => this.gameContext;

    Task<long> IGuestClockSyncHost.RequestServerTimeAsync() => this.Server.GetTimeStamp();

    bool IGuestFrameUploaderHost.CanUploadFrames => this.CanUploadFrames;

    IReadOnlyList<HeroCommandMessage> IGuestFrameUploaderHost.GetPendingCommands(long nowMs)
        => this.localActions.Commands.GetPending(nowMs);

    Task IGuestFrameUploaderHost.UploadClientFrameAsync(ClientWorldFrame frame)
        => this.Server.UploadClientWorldFrame(frame);

    long IGuestFrameUploaderHost.AppliedLootAward => this.ClientWorld?.AppliedLootAward ?? 0;
    long IGuestFrameUploaderHost.AppliedItemDropAward => this.ClientWorld?.AppliedItemDropAward ?? 0;
}
