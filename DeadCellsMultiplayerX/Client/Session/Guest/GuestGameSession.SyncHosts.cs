namespace DeadCellsMultiplayerX.Client.Session.Guest;

using dc.en;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Animation;

internal sealed partial class GuestGameSession
{
    private Task<bool>? heroCommandTask;
    private HeroCommandMessage[] heroCommandBatch = [];
    private long nextHeroCommandRetryMs;

    bool IGuestClockSyncHost.CanRequestServerTime => this.protocolValidated && !this.IsDisposed;

    SynchronizationContext IGuestClockSyncHost.GameContext => this.gameContext;

    Task<long> IGuestClockSyncHost.RequestServerTimeAsync() => this.Server.GetTimeStamp();

    bool IGuestFrameUploaderHost.CanUploadFrames => this.CanUploadFrames;
    int IGuestFrameUploaderHost.GetHeroGeneration(Hero hero) => this.localActions.ObserveLevel(hero);
    List<HeroCombatVisualSample>? IGuestFrameUploaderHost.CaptureCombatVisuals(Hero hero, LevelKey level,
        NativeAnimationCapture animations, long nowMs) => this.localActions.CaptureCombatVisuals(hero, level, animations, nowMs);

    HeroCommandMessage? IGuestFrameUploaderHost.RetainRequiredLoadout(HeroSpawn spawn, int generation, long nowMs)
    {
        if (!this.localActions.Commands.TryGetRequiredLoadout(nowMs, generation, out var command, out var loadout))
        {
            return null;
        }
        spawn.Loadout = loadout;
        return command;
    }

    Task IGuestFrameUploaderHost.UploadClientFrameAsync(ClientWorldFrame frame)
        => this.Server.UploadClientWorldFrame(frame);

    long IGuestFrameUploaderHost.AppliedLootAward => this.ClientWorld?.AppliedLootAward ?? 0;
    long IGuestFrameUploaderHost.AppliedItemDropAward => this.ClientWorld?.AppliedItemDropAward ?? 0;

    internal void RecordHeroVisualEffect(Hero hero, HeroVisualEffectData effect)
        => this.Uploader.RecordVisualEffect(hero, effect);

    private void SendPendingHeroCommands(long nowMs)
    {
        if (this.heroCommandTask != null)
        {
            if (!this.heroCommandTask.IsCompleted)
            {
                return;
            }

            if (this.heroCommandTask.IsCompletedSuccessfully && this.heroCommandTask.Result)
            {
                this.localActions.Commands.AcknowledgeBatch(this.heroCommandBatch);
            }
            else
            {
                if (this.heroCommandTask.Exception != null)
                {
                    this.Logger.Debug(this.heroCommandTask.Exception, "Hero command batch upload failed");
                }
                this.nextHeroCommandRetryMs = nowMs + 100;
            }
            this.heroCommandTask = null;
            this.heroCommandBatch = [];
        }

        if (!this.CanRecordActions || nowMs < this.nextHeroCommandRetryMs)
        {
            return;
        }

        const int batchSize = 32;
        this.localActions.FlushMobReports(batchSize);
        this.heroCommandBatch = [.. this.localActions.Commands.GetPending(nowMs, batchSize)];
        if (this.heroCommandBatch.Length > 0)
        {
            this.heroCommandTask = this.SendHeroCommandsAsync(this.heroCommandBatch);
            _ = this.heroCommandTask.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private async Task<bool> SendHeroCommandsAsync(HeroCommandMessage[] commands)
        => await this.Server.SubmitHeroCommands(commands).ConfigureAwait(false);
}
