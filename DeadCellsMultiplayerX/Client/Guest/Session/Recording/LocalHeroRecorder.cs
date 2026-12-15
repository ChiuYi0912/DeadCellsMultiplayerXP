namespace DeadCellsMultiplayerX.Client.Guest.Session.Recording;

using dc.en;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels;
using DeadCellsMultiplayerX.Client.Guest.Session.Rpc;
using DeadCellsMultiplayerX.Client.Integration.Events;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Loadout;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Networking.HeroMessages;
using ModCore.Events;
using Serilog;

internal sealed class LocalHeroRecorder : IDisposable, IOnGuestLevelEntered, IOnLocalHeroInitDone
{
    private static readonly ILogger Logger = Log.ForContext<LocalHeroRecorder>();

    private readonly GuestLevelLoader levels;
    private readonly GuestClockSync clock;
    private readonly string localGuid;
    private readonly HeroAttackOrigins origins;

    private readonly HeroEquipmentActions equipment;
    private readonly HeroParticleEffects particles;
    private readonly HeroSpriteEffects sprites;
    private readonly MobCombatReports reports;

    internal HeroCombatVisuals Visuals { get; }
    internal ClientWorld? World => this.levels.World;

    private bool disposed;
    internal bool CanUploadEffects => this.levels.CanUploadFrames;
    internal int Generation { get; private set; }

    internal dc.pr.Level? LocalLevel { get; private set; }
    internal HeroCommandQueue Commands { get; } = new();
    internal Hero? LocalHero { get; private set; }

    internal LocalHeroRecorder(GuestLevelLoader levels, GuestClockSync clock, string localGuid)
    {
        this.levels = levels;
        this.clock = clock;
        this.localGuid = localGuid;
        this.LocalHero = dc.pr.Game.Class.ME?.hero;
        this.origins = new(this);
        this.equipment = new(this, this.origins);
        this.particles = new(this, this.origins);
        this.sprites = new(this, this.origins, this.particles);
        this.Visuals = new(this, this.origins);
        this.reports = new(this, this.origins);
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
        var isCurrentLocalHero = !this.disposed && !this.levels.IsStopping && ReferenceEquals(hero, dc.pr.Game.Class.ME?.hero);
        if (isCurrentLocalHero)
        {
            this.OnLevelEntered(hero);
        }
    }

    /// <summary>
    /// 仅由时间线交付的帧确认命令；普通推送与补发共用此入口。
    /// </summary>
    internal bool AcknowledgeCommand(HeroEventMessage message, CommandResultData result)
        => !this.levels.IsStopping && this.Commands.Acknowledge(message, result, this.localGuid);

    internal bool IsLocalHero(Hero? hero) => hero != null && ReferenceEquals(hero, this.LocalHero);

    internal int ObserveLevel(Hero hero)
    {
        var changedLevel = this.IsLocalHero(hero) && !ReferenceEquals(this.LocalLevel, hero._level);
        if (changedLevel)
        {
            this.OnLevelEntered(hero);
        }
        return this.Generation;
    }

    void IOnGuestLevelEntered.OnGuestLevelEntered(GuestLevelLoader levels)
    {
        var enteredNextLevel = levels == this.levels && levels.MinimumEpochExclusive >= 0;
        if (enteredNextLevel)
        {
            this.OnLevelEntered(dc.pr.Game.Class.ME.hero);
        }
    }

    private void OnLevelEntered(Hero? hero)
    {
        this.LocalHero = hero;
        this.LocalLevel = hero?._level;
        this.Commands.DiscardPending();
        this.AdvanceHeroGeneration();
    }

    private void AdvanceHeroGeneration(bool epochChanged = false)
    {
        this.Generation++;
        this.origins.Clear();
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
        var world = this.World;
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
        var key = GameLevels.KeyOfActiveLevel(dc.pr.Game.Class.ME, level);
        // Native state reads can re-enter game code. Do not publish into a replaced world/hero.
        var isStaleWorldNow = !key.IsValid || !this.CanRecord(hero) || this.Generation != current || !ReferenceEquals(level, hero._level)
            || !ReferenceEquals(world, this.World) || world.Epoch != epoch;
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
            ClientTimeMs = this.clock.SyncedTimeMs,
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

    internal bool CanRecord(Hero hero) => !this.disposed && this.levels.CanRecordActions
        && !hero.destroyed && this.IsLocalHero(hero);

    internal IReadOnlyList<HeroCommandMessage> GetPendingCommands(long nowMs, int batchSize)
    {
        this.reports.FlushMobReports(batchSize);
        return this.Commands.GetPending(nowMs, batchSize);
    }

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
        this.reports.Dispose();
        this.Visuals.Dispose();
        this.sprites.Dispose();
        this.particles.Dispose();
        this.equipment.Dispose();
    }
}
