namespace DeadCellsMultiplayerX.Client.World.Heroes.Remote;

using dc;
using dc.en;
using dc.pr;
using DeadCellsMultiplayerX.Client.World.Animation;
using DeadCellsMultiplayerX.Client.World.Frames;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Gameplay.Entities;
using DeadCellsMultiplayerX.Gameplay.Levels;
using ModCore.Storage;
using ModCore.Utilities;
using Serilog;

/// <summary>Visible remote actor and owner of its presentation resources and combat proxy.</summary>
internal sealed class RemoteHero : KingSkin, IHxbitSerializable<RemoteHero.IHxData>
{
    private static readonly ILogger Logger = Log.ForContext<RemoteHero>();
    private readonly WorldFrameHistory history;
    private readonly Func<long> syncedTimeMs;
    private readonly SpriteAnimationPlayer animation;
    private RemoteHeroProxy? proxy;
    private LevelKey targetLevel;
    private bool componentsReleased;
    private bool loggedFirstTick;
    private bool loggedLevelWait;

    public RemoteHero(Level level, WorldFrameHistory history, string guid,
        Func<long> syncedTimeMs, int x = 0, int y = 0)
        : base(level, x, y)
    {
        this.history = history;
        this.Guid = guid;
        this.syncedTimeMs = syncedTimeMs;
        this.CreatedLevel = GameLevels.KeyOf(level);
        this.Motion = new RemoteHeroMotion(this);
        this.animation = new();
        this.Appearance = new RemoteHeroAppearance(this);
        this.Effects = new RemoteHeroEffects(this);
        _ = this.set_easeSpritePos(false);
        this.hasWineGlass = false;
    }

    public string Guid { get; }
    public LevelKey CreatedLevel { get; }
    public int HeroGeneration { get; private set; }
    public bool IsActive => !this.componentsReleased && !this.destroyed;
    public long SyncedTimeMs => this.syncedTimeMs();
    public RemoteHeroMotion Motion { get; }
    public RemoteHeroAppearance Appearance { get; }
    public RemoteHeroEffects Effects { get; }
    public RemoteHeroProxy? Proxy => this.proxy is { IsAlive: true } ? this.proxy : null;

    public override void init()
    {
        base.init();
        this.hasRepelling = false;
        this.hasGravity = false;
        this.gravity = 0;
        this.collisionMode = new CollisionMode.None();
        this.frict = 0;
    }

    public override void initGfx()
    {
        this.animation?.Reset();
        base.initGfx();
        this.spr.get_anim().removeAllStateAnims();
        this.createConfLight("Hero".AsHaxeString());

        this.Appearance?.Invalidate();
    }

    public void SyncSpawnState(HeroSpawn spawn)
    {
        if (!this.IsActive)
        {
            return;
        }
        if (this.Appearance.TryRefreshFromSpawn(spawn))
        {
            this.animation.Reset();
        }
        this.EnsureProxy()?.SyncLoadout(spawn.Loadout, spawn.Version);
    }

    private RemoteHeroProxy? EnsureProxy()
    {
        var level = this._level;
        var isNotActiveOrLevelIsMissing = !this.IsActive || level == null;
        if (isNotActiveOrLevelIsMissing)
        {
            return null;
        }
        var isProxyMatchesLevel = this.proxy?.MatchesLevel(level) == true;
        if (isProxyMatchesLevel)
        {
            return this.proxy;
        }

        this.ResetProxy();
        if (!this.IsActive || !ReferenceEquals(this._level, level))
        {
            return null;
        }

        var hasProxy = this.proxy != null;
        if (hasProxy)
        {
            return null;
        }

        var created = RemoteHeroProxy.CreateClient(level.game, level);
        var shouldDispose = !this.IsActive || !ReferenceEquals(this._level, level) || this.proxy != null;
        if (shouldDispose)
        {
            created?.Dispose();
            return null;
        }

        this.proxy = created;
        return created;
    }

    private void ResetProxy()
    {
        var previous = this.proxy;
        this.proxy = null;
        previous?.Dispose();
    }

    public void SnapToState(HeroDynamic state)
    {
        this.HeroGeneration = state.HeroGeneration;
        this.targetLevel = LevelKey.Make(state.LevelId, state.SubLevelIndex);
        this.Motion.SnapTo(state.Pos);
    }

    public override void fixedUpdate()
    {
        if (!this.IsActive)
        {
            return;
        }
        var nowSec = this.SyncedTimeMs / 1000.0;
        if (this.history.TryGetHeroBracket(this.Guid, nowSec,
                out var previous, out var next, out var alpha, out var renderTimeSec))
        {
            var makeDiffersFromTargetLevel = LevelKey.Make(previous.LevelId, previous.SubLevelIndex) != this.targetLevel;
            if (makeDiffersFromTargetLevel)
            {
                if (!this.loggedLevelWait)
                {
                    this.loggedLevelWait = true;
                    Logger.Information("RemoteHero {Guid} waiting for level {Target}: sample={Level}#{SubLevel}",
                        this.Guid, this.targetLevel, previous.LevelId, previous.SubLevelIndex);
                }
                base.fixedUpdate();
                return;
            }
            if (!this.loggedFirstTick)
            {
                this.loggedFirstTick = true;
                Logger.Information("RemoteHero {Guid} first tick: {Level}#{SubLevel}",
                    this.Guid, next.LevelId, next.SubLevelIndex);
            }
            this.Motion.InterpolateMotion(previous.Pos, next.Pos, alpha);
            if (previous.Affects is { Count: > 0 } entries)
            {
                AffectCodec.UpsertActiveAffects(this, AffectEntry.ValidEntries(entries), nowSec, this.cd?.baseFps ?? 60.0);
            }
            this.animation.SyncAnimation(this.spr, previous.Animation, next.Animation, renderTimeSec);
        }
        base.fixedUpdate();
    }

    internal bool CanPresent(HeroEventMessage message) => this.IsActive
        && message.LevelId == this.CreatedLevel.LevelId
        && message.SubLevelIndex == this.CreatedLevel.SubLevelIndex;

    internal void ResetPresentation()
    {
        try
        {
            this.Effects?.Clear();
        }
        finally
        {
            this.ResetProxy();
        }
    }

    public override void destroy()
    {
        try
        {
            this.ReleaseComponents();
        }
        finally
        {
            base.destroy();
        }
    }

    public override void dispose()
    {
        try
        {
            this.ReleaseComponents();
        }
        finally
        {
            base.dispose();
        }
    }

    private void ReleaseComponents()
    {
        if (this.componentsReleased)
        {
            return;
        }
        this.componentsReleased = true;
        try
        {
            this.ResetPresentation();
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "RemoteHero component cleanup failed: {Guid}", this.Guid);
        }
        this.animation?.Reset();
    }

    public override bool _isOnScreen() => true;
    public sealed class IHxData { }
    IHxData IHxbitSerializable<IHxData>.GetData() => new();
    void IHxbitSerializable<IHxData>.SetData(IHxData data) { }
}
