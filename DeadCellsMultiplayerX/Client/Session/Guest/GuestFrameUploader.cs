namespace DeadCellsMultiplayerX.Client.Session.Guest;

using dc.en;
using dc.libs.heaps.slib;
using dc.pr;
using DeadCellsMultiplayerX.Client.World.Heroes.Local;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Engine.Utilities;
using Serilog;


internal sealed class GuestFrameUploader(IGuestFrameUploaderHost host, ILogger logger)
{
    private readonly ClientFrameSendBuffer sendBuffer = new(host.GetPendingCommands);
    private readonly LocalHeroAnimationCapture animations = new();

    private readonly IGuestFrameUploaderHost host = host;
    private readonly ILogger logger = logger
            ?? throw new ArgumentNullException(nameof(logger));

    private Task? uploadTask;
    private long lastUploadErrorLogMs;
    private volatile bool disposed;
    public bool UploadBroken { get; private set; }

    public void MarkDisposed() => this.disposed = true;

    public Task CompleteAsync() => this.uploadTask ?? Task.CompletedTask;

    public void RegisterHooks(HookGroup hooks) => hooks.Subscribe(
            () => Hook_AnimManager._update += this.Hook_AnimManager__update,
            () => Hook_AnimManager._update -= this.Hook_AnimManager__update);

    private void Hook_AnimManager__update(Hook_AnimManager.orig__update orig, AnimManager self, double dt)
    {
        orig(self, dt);
        if (this.animations.Tracks(self) && !self.destroyed && !this.disposed && this.host.CanUploadFrames)
        {
            this.animations.Observe(self, this.host.SyncedTimeMs);
        }
    }

    /// <summary>Captures the local hero and sends at most one in-flight frame.</summary>
    public void CaptureAndUpload(Hero hero)
    {
        if (!this.host.CanUploadFrames || this.disposed || this.UploadBroken)
        {
            return;
        }

        var game = Game.Class.ME;
        if (hero != game?.hero || hero.destroyed || !hero.initDone || hero.spr == null)
        {
            return;
        }

        var levelKey = LevelUtils.KeyOfActiveLevel(game, hero._level);
        if (!levelKey.IsValid)
        {
            return;
        }

        var epoch = this.sendBuffer.Epoch;
        var capturedTimeMs = this.host.SyncedTimeMs;
        var appliedPickupAward = this.host.AppliedItemDropAward;
        var animation = this.animations.Capture(hero.spr, levelKey, capturedTimeMs);
        var (spawn, state) = HeroUtils.Collect(hero, this.host.LocalGuid, capturedTimeMs, animation);

        // Native reads can reenter level loading. Publish only a still-current capture.
        if (!this.host.CanUploadFrames || this.disposed || this.UploadBroken
            || this.sendBuffer.Epoch != epoch || game != Game.Class.ME
            || hero != game?.hero || hero.destroyed || this.host.AppliedItemDropAward != appliedPickupAward
            || new LevelKey(state.LevelId, state.SubLevelIndex) != levelKey
            || LevelUtils.KeyOfActiveLevel(game, hero._level) != levelKey)
        {
            return;
        }

        state.AnimationChanges = this.animations.CopyRecentChanges(capturedTimeMs);
        this.sendBuffer.StoreCapture(spawn, state, capturedTimeMs);

        if (this.uploadTask != null && !this.uploadTask.IsCompleted)
        {
            return;
        }

        var frame = this.sendBuffer.BuildFrameAndRecord(this.host.AppliedLootAward, appliedPickupAward);
        if (frame == null)
        {
            return;
        }

#if DEBUG
        if (WorldFrameDebug.ConsumeSkipClientUpload())
        {
            return;
        }
#endif

        this.uploadTask = this.RunUploadAsync(frame);
    }

    public ClientFrameBundle BuildBundle(ClientFrameRangeRequest request)
        => this.sendBuffer.BuildBundle(request);

    public void SetEpoch(int epoch)
    {
        if (epoch > this.sendBuffer.Epoch)
        {
            this.animations.Reset();
        }
        this.sendBuffer.SetEpoch(epoch);
    }

    public void ResetLocalHeroState()
    {
        this.animations.Reset();
        this.sendBuffer.ResetLocalHeroState();
    }

    public void Clear()
    {
        this.animations.Reset();
        this.sendBuffer.Clear();
    }

    private async Task RunUploadAsync(ClientWorldFrame frame)
    {
        try
        {
            await this.host.UploadClientFrameAsync(frame).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            this.HandleUploadFailure(ex);
        }
    }

    private void HandleUploadFailure(Exception ex)
    {
        if (this.disposed)
        {
            return;
        }

        if (ex is StreamJsonRpc.ConnectionLostException
            or OperationCanceledException)
        {
            this.UploadBroken = true;
            return;
        }

        var now = Environment.TickCount64;
        if (now - this.lastUploadErrorLogMs < 1000)
        {
            return;
        }

        this.lastUploadErrorLogMs = now;
        this.logger.Warning(
            "UploadClientWorldFrame failed: {Message}",
            ex.Message);
    }
}
