namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

using dc.en;
using DeadCellsMultiplayerX.Client.Integration.Events;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Loadout;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Networking.HeroMessages;
using ModCore.Events;
using Serilog;

internal sealed class LocalHeroActionRecorder : IDisposable, IEventReceiver, IOnLocalHeroInitDone
{
    private static readonly ILogger Logger = Log.ForContext<LocalHeroActionRecorder>();

    private readonly GuestGameSession session;

    private bool disposed;
    internal bool CanUploadEffects => this.session.CanUploadFrames;
    internal int Generation { get; private set; }

    internal dc.pr.Level? LocalLevel { get; private set; }
    internal HeroCommandQueue Commands { get; } = new();
    internal Hero? LocalHero { get; private set; }

    internal LocalHeroActionRecorder(GuestGameSession session)
    {
        this.session = session;
        this.LocalHero = GuestGameSession.Game?.hero;
        EventSystem.AddReceiver(this);
    }

    internal void ObserveEpoch(int epoch)
    {
        var didCommandEpochAdvance = !this.disposed && this.Commands.ObserveEpoch(epoch);
        if (didCommandEpochAdvance)
        {
            this.AdvanceHeroGeneration(epochChanged: true);
        }
    }

    void IOnLocalHeroInitDone.OnHeroInitDone(Hero hero)
    {
        var isCurrentLocalHero = !this.disposed && !this.session.IsDisposed && ReferenceEquals(hero, GuestGameSession.Game?.hero);
        if (isCurrentLocalHero)
        {
            this.OnLevelEntered(hero);
        }
    }

    internal bool IsLocalHero(Hero hero) => ReferenceEquals(hero, this.LocalHero);

    internal int ObserveLevel(Hero hero)
    {
        var isLocalHeroAndNotLocalLevelMatchesLevel = this.IsLocalHero(hero) && !ReferenceEquals(this.LocalLevel, hero._level);
        if (isLocalHeroAndNotLocalLevelMatchesLevel)
        {
            this.OnLevelEntered(hero);
        }
        return this.Generation;
    }

    internal void OnLevelEntered(Hero? hero)
    {
        this.LocalHero = hero;
        this.LocalLevel = hero?._level;
        this.Commands.DiscardPending();
        this.AdvanceHeroGeneration();
    }

    private void AdvanceHeroGeneration(bool epochChanged = false)
    {
        this.Generation++;
        EventSystem.BroadcastEvent<IOnHeroGenerationChanged, IOnHeroGenerationChanged.Change>(
            new(this, epochChanged), EventSystem.ExceptionHandingFlags.Continue);
    }

    internal bool RecordCommand<TData>(Hero hero, TData data, long actionId = 0, HeroExecutionState? pose = null,
        PlayerLoadout? requiredLoadout = null) where TData : class
        => this.RecordCommand(hero, data, out _, actionId, pose, requiredLoadout);

    internal bool RecordCommand<TData>(Hero hero, TData data, out long commandId, long actionId = 0,
        HeroExecutionState? pose = null, PlayerLoadout? requiredLoadout = null) where TData : class
    {
        commandId = 0;
        var world = this.session.ClientWorld;
        if (!this.CanRecord(hero) || world == null)
        {
            return false;
        }

        var worldEpochIsNegative = world.Epoch < 0;
        if (worldEpochIsNegative)
        {
            return false;
        }
        var epoch = world.Epoch;
        var current = this.ObserveLevel(hero);
        var level = hero._level;
        var key = GameLevels.KeyOfActiveLevel(GuestGameSession.Game, level);
        // Native state reads can re-enter game code. Do not publish into a replaced world/hero.
        var isStaleWorldNow = !key.IsValid || !this.CanRecord(hero) || this.Generation != current || !ReferenceEquals(level, hero._level)
            || !ReferenceEquals(world, this.session.ClientWorld) || world.Epoch != epoch;
        if (isStaleWorldNow)
        {
            return false;
        }
        var (typeId, payload) = HeroMessageProtocol.Codec.Encode(data, HeroMessageDirection.ClientToServer);
        var command = new HeroCommandMessage
        {
            Epoch = epoch,
            CommandId = this.Commands.NextCommandId(),
            TypeId = typeId,
            Payload = payload,
            ClientTimeMs = this.session.SyncedTimeMs,
            LevelId = key.LevelId,
            SubLevelIndex = key.SubLevelIndex,
            ActionId = actionId,
            HeroGeneration = current,
            ReleasePose = pose,
        };
        if (this.Commands.TryEnqueue(command, requiredLoadout))
        {
            commandId = command.CommandId;
            return true;
        }
        Logger.Warning("Hero command queue unavailable: epoch={Epoch} type={TypeId} pending={Pending}",
            epoch, typeId, this.Commands.PendingCount);
        return false;
    }

    internal bool CanRecord(Hero hero) => !this.disposed && this.session.CanRecordActions
        && !hero.destroyed && this.IsLocalHero(hero);

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }
        this.disposed = true;
        EventSystem.RemoveReceiver(this);
        this.Commands.Clear();
        this.LocalHero = null;
        this.LocalLevel = null;
        this.AdvanceHeroGeneration(epochChanged: true);
    }
}
