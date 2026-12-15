namespace DeadCellsMultiplayerX.Client.Guest.Session.Upload;

using dc.en;
using dc.pr;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels;
using DeadCellsMultiplayerX.Client.Guest.Session.Recording;
using DeadCellsMultiplayerX.Client.Integration.Events;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Gameplay.Animation;
using DeadCellsMultiplayerX.Gameplay.Levels;
using Microsoft.VisualStudio.Threading;
using ModCore.Events;
using Serilog;

internal sealed class GuestFrameUploader : IOnGuestLevelEntered, IOnHeroVisualEffect, IOnLocalHeroPostUpdate, IOnLocalHeroInitDone, System.IAsyncDisposable
{
    private readonly GuestGameSession session;
    private readonly LocalHeroRecorder actions;
    private static readonly ILogger logger = Log.ForContext<GuestFrameUploader>();
    private readonly ClientFrameSendBuffer sendBuffer = new();
    private readonly AnimationRecorder animations;

    private Task? uploadTask;
    private long lastUploadErrorLogMs;
    public bool UploadBroken { get; private set; }

    internal GuestFrameUploader(GuestGameSession session, LocalHeroRecorder actions)
    {
        this.session = session;
        this.actions = actions;

        this.animations = new(() => this.session.SyncedTimeMs, () => this.session.CanUploadFrames);
        EventSystem.AddReceiver(this);
    }

    void IOnLocalHeroInitDone.OnHeroInitDone(Hero hero)
    {
        var shouldResetLocalHeroState = !this.session.IsDisposed && ReferenceEquals(hero, Game.Class.ME?.hero);
        if (shouldResetLocalHeroState)
        {
            this.ResetLocalHeroState();
        }
    }

    void IOnHeroVisualEffect.OnHeroVisualEffect(IOnHeroVisualEffect.Sample sample)
    {
        var (source, hero, effect) = sample;
        var sourceDiffersFromActions = source != this.actions;
        if (sourceDiffersFromActions)
        {
            return;
        }
        var canSkipVisualEffect = this.UploadBroken
            || !this.session.CanUploadFrames
            || !effect.IsValid();
        if (canSkipVisualEffect)
        {
            return;
        }

        var game = Game.Class.ME;
        var epoch = this.sendBuffer.Epoch;
        var level = hero._level;
        var key = GameLevels.KeyOfActiveLevel(game, level);
        var isEffectOutsideCurrentWorld = !key.IsValid || epoch != this.sendBuffer.Epoch || hero.destroyed
            || !ReferenceEquals(hero, game?.hero) || !ReferenceEquals(level, hero._level)
            || !this.session.CanUploadFrames;
        if (isEffectOutsideCurrentWorld)
        {
            return;
        }

        this.sendBuffer.RecordVisualEffect(key, this.actions.ObserveLevel(hero),
        new HeroVisualEffectSample(this.session.SyncedTimeMs, effect));
    }

    void IOnLocalHeroPostUpdate.OnPostUpdate(Hero hero)
    {
        var isFrameUploadUnavailable = !this.session.CanUploadFrames || this.UploadBroken;
        if (isFrameUploadUnavailable)
        {
            return;
        }

        var game = Game.Class.ME;
        var cannotCaptureHero = hero != game?.hero || hero.destroyed || !hero.initDone;
        if (cannotCaptureHero)
        {
            return;
        }

        var sprite = hero.spr;
        if (sprite == null)
        {
            return;
        }

        var levelKey = GameLevels.KeyOfActiveLevel(game, hero._level);
        if (!levelKey.IsValid)
        {
            return;
        }

        var epoch = this.sendBuffer.Epoch;
        var capturedTimeMs = this.session.SyncedTimeMs;
        var world = this.session.ClientWorld;
        var appliedPickupAward = world?.AppliedItemDropAward ?? 0;

        bool IsCaptureCurrent() => !this.UploadBroken && this.session.CanUploadFrames
            && this.sendBuffer.Epoch == epoch && this.session.ClientWorld == world
            && game == Game.Class.ME && hero == game?.hero && !hero.destroyed
            && (world?.AppliedItemDropAward ?? 0) == appliedPickupAward
            && GameLevels.KeyOfActiveLevel(game, hero._level) == levelKey;

        var animation = this.animations.Capture(sprite, levelKey, capturedTimeMs);
        var (spawn, state) = LocalHeroSnapshot.Capture(hero, this.session.LocalGuid, levelKey, capturedTimeMs);

        if (!IsCaptureCurrent())
        {
            return;
        }

        state.Animation = animation;
        state.HeroGeneration = this.actions.ObserveLevel(hero);
        var waitingCommand = this.RetainRequiredLoadout(spawn, state.HeroGeneration, capturedTimeMs);
        var uploadInProgress = this.uploadTask is { IsCompleted: false };
        if (uploadInProgress)
        {
            return;
        }

        var combatVisuals = this.actions.Visuals.CaptureCombatVisuals(hero, levelKey, this.animations, capturedTimeMs);
        var didCaptureBecomeStale = !IsCaptureCurrent() || this.actions.ObserveLevel(hero) != state.HeroGeneration;
        if (didCaptureBecomeStale)
        {
            return;
        }

        this.sendBuffer.StoreCapture(spawn, state, capturedTimeMs, combatVisuals);
        var frame = this.sendBuffer.BuildFrameAndRecord(world?.AppliedLootAward ?? 0, appliedPickupAward,
            forceSpawn: waitingCommand != null);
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

        waitingCommand?.RequiredLoadoutFrame ??= frame.Sequence;

        this.uploadTask = this.RunUploadAsync(frame);
    }

    private HeroCommandMessage? RetainRequiredLoadout(HeroSpawn spawn, int generation, long nowMs)
    {
        if (!this.actions.Commands.TryGetRequiredLoadout(nowMs, generation, out var command, out var loadout))
        {
            return null;
        }
        spawn.Loadout = loadout;
        return command;
    }

    public ClientFrameBundle BuildBundle(ClientFrameRangeRequest request)
        => this.session.CanUploadFrames
            ? this.sendBuffer.BuildBundle(request)
            : new ClientFrameBundle { Unavailable = true };

    public void SetEpoch(int epoch)
    {
        var epochExceedsSendBufferEpoch = epoch > this.sendBuffer.Epoch;
        if (epochExceedsSendBufferEpoch)
        {
            this.animations.Clear();
        }
        this.sendBuffer.SetEpoch(epoch);
    }

    void IOnGuestLevelEntered.OnGuestLevelEntered(GuestLevelLoader levels)
    {
        if (levels == this.session.Levels)
        {
            this.ResetLocalHeroState();
        }
    }

    private void ResetLocalHeroState()
    {
        this.animations.Clear();
        this.sendBuffer.ResetLocalHeroState();
    }

    public ValueTask DisposeAsync()
    {
        EventSystem.RemoveReceiver(this);
        this.animations.Dispose();
        this.sendBuffer.Clear();
        return new ValueTask(this.uploadTask ?? Task.CompletedTask);
    }

    private async Task RunUploadAsync(ClientWorldFrame frame)
    {
        try
        {
            await this.session.Server.UploadClientWorldFrame(frame).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await this.session.GameContext;
            this.OnUploadFailed(ex);
        }
    }

    private void OnUploadFailed(Exception ex)
    {
        if (this.session.IsDisposed)
        {
            return;
        }

        var uploadDisconnected = ex is StreamJsonRpc.ConnectionLostException
            or OperationCanceledException;
        if (uploadDisconnected)
        {
            this.UploadBroken = true;
            return;
        }

        var now = Environment.TickCount64;
        var isErrorLogThrottled = now - this.lastUploadErrorLogMs < 1000;
        if (isErrorLogThrottled)
        {
            return;
        }

        this.lastUploadErrorLogMs = now;
        logger.Warning(
            "UploadClientWorldFrame failed: {Message}",
            ex.Message);
    }
}
