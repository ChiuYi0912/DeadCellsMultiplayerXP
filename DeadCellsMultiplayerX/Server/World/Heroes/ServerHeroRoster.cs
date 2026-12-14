namespace DeadCellsMultiplayerX.Server.World.Heroes;

using dc;
using dc.en;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Server.World.Heroes.Replication;
using DeadCellsMultiplayerX.Server.World.Replication.Frames;

/// <summary>Owns each connected client's unique Hero for one server world.</summary>
internal sealed class ServerHeroRoster : IDisposable
{
    private const long StaleStateMs = 2000;
    private readonly Thread gameThread = Thread.CurrentThread;
    private readonly HashSet<string> clientIds;
    private readonly Dictionary<string, ServerHero> heroes;
    private Game? game;
    private Level? entryLevel;
    private bool disposed;

    public ServerHeroRoster(IReadOnlyCollection<string> clientIds)
    {
        this.clientIds = new HashSet<string>(clientIds.Count, StringComparer.Ordinal);
        this.heroes = new Dictionary<string, ServerHero>(clientIds.Count, StringComparer.Ordinal);
        foreach (var id in clientIds)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            this.clientIds.Add(id);
        }
    }

    internal Hero? NativeHero { get; private set; }
    internal event Action<Hero>? CombatTargetInvalidated;

    public int ClientCount => this.clientIds.Count;
    public IReadOnlyCollection<ServerHero> Heroes => this.heroes.Values;

    public void Initialize(Game game, Level entryLevel)
    {
        this.VerifyActive();

        this.game = game;
        this.entryLevel = entryLevel;
        this.NativeHero = game.hero;
        this.NeutralizeServerHero();

        foreach (var id in this.clientIds.ToArray())
        {
            this.VerifyActive();
            var containsIdAndNotContainsId = this.clientIds.Contains(id) && !this.heroes.ContainsKey(id);
            if (containsIdAndNotContainsId)
            {
                this.CreateHero(id);
            }
        }
    }

    public void AddClient(string clientId)
    {
        this.VerifyActive();
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        if (!this.clientIds.Add(clientId))
        {
            return;
        }
        var hasGame = this.game != null;
        if (hasGame)
        {
            this.CreateHero(clientId);
        }
    }

    private void CreateHero(string clientId)
    {
        var game = this.game ?? throw new InvalidOperationException("Client heroes are not initialized.");
        var level = this.entryLevel ?? throw new InvalidOperationException("Client heroes have no entry level.");
        var entryHero = game.hero ?? throw new InvalidOperationException("Native level has no entry Hero.");
        var hero = new ServerHero(game, level, clientId, entryHero.cx, entryHero.cy);
        var shouldDispose = this.disposed || !this.clientIds.Contains(clientId);
        if (shouldDispose)
        {
            hero.Dispose();
            if (this.disposed)
            {
                throw new OperationCanceledException("Client hero creation was stopped.");
            }
            return;
        }
        this.heroes.Add(clientId, hero);
    }

    public ServerHero Get(string clientId)
    {
        this.VerifyActive();
        return this.heroes[clientId];
    }

    public bool TryGet(string clientId, out ServerHero hero)
    {
        this.VerifyGameThread();
        return this.heroes.TryGetValue(clientId, out hero!);
    }

    public bool TryGet(Entity? entity, out ServerHero hero)
    {
        this.VerifyGameThread();
        var pointer = entity?.HashlinkPointer ?? 0;
        var pointerIsNonzero = pointer != 0;
        if (pointerIsNonzero)
        {
            foreach (var candidate in this.heroes.Values)
            {
                var hashlinkPointerMatchesPointer = candidate.Entity.HashlinkPointer == pointer;
                if (hashlinkPointerMatchesPointer)
                {
                    hero = candidate;
                    return true;
                }
            }
        }
        hero = null!;
        return false;
    }

    public bool SyncHeroScope(ServerHero hero, Level level, PosVector position, int generation)
    {
        this.VerifyActive();
        var cannotSyncHeroScope = generation < 0 || generation < hero.HeroGeneration;
        if (cannotSyncHeroScope)
        {
            return false;
        }
        var notMatchesLevelOrHero = !hero.MatchesLevel(level) || (hero.HeroGeneration >= 0 && generation != hero.HeroGeneration);
        if (notMatchesLevelOrHero)
        {
            var game = this.game ?? throw new InvalidOperationException("Client heroes are not initialized.");
            this.DisableCombat(hero);
            var cannotSyncHeroScopeNow = this.disposed || !this.heroes.TryGetValue(hero.OwnerGuid, out var current)
                || !ReferenceEquals(current, hero);
            if (cannotSyncHeroScopeNow)
            {
                return false;
            }
            hero.ChangeLevel(game, level, position.CX, position.CY);
        }
        hero.SetHeroGeneration(generation);
        return true;
    }

    public void Sync(ClientFrameCollector frames, long nowMs)
    {
        this.VerifyActive();
        var game = this.game ?? throw new InvalidOperationException("Client heroes are not initialized.");
        this.NeutralizeServerHero();
        foreach (var hero in this.heroes.Values.ToArray())
        {
            if (this.disposed)
            {
                return;
            }
            var notTryGetValueOrNotCurrentMatchesHeroNow = !this.heroes.TryGetValue(hero.OwnerGuid, out var current) || !ReferenceEquals(current, hero);
            if (notTryGetValueOrNotCurrentMatchesHeroNow)
            {
                continue;
            }
            if (!frames.TryGetFreshHeroState(hero.OwnerGuid, nowMs, StaleStateMs, out var state) || state.Pos == null)
            {
                this.DisableCombat(hero);
                continue;
            }
            var level = GameLevels.ResolveLevel(game, state.LevelId, state.SubLevelIndex);
            if (level == null)
            {
                this.DisableCombat(hero);
                continue;
            }
            if (!this.SyncHeroScope(hero, level, state.Pos, state.HeroGeneration))
            {
                continue;
            }
            if (this.disposed)
            {
                return;
            }
            if (!hero.IsAlive)
            {
                continue;
            }
            var isDeadOrLifeIsNonpositive = state.IsDead || state.Life <= 0;
            if (isDeadOrLifeIsNonpositive)
            {
                this.DisableCombat(hero);
            }

            if (!hero.IsAlive)
            {
                continue;
            }
            ServerHeroStateMirror.SyncFromSnapshot(hero, state);
            if (hero.IsAlive)
            {
                hero.UpdateCombat(level, state.Life, state.MaxLife, state.IsDead);
            }
        }
    }

    private void DisableCombat(ServerHero hero)
    {
        if (hero.CombatEnabled)
        {
            var target = hero.Hero;
            hero.DisableCombat();
            this.CombatTargetInvalidated?.Invoke(target);
        }
    }

    private void NeutralizeServerHero()
    {
        var hero = this.NativeHero;
        if (hero == null || hero.destroyed)
        {
            return;
        }
        if (hero._targetable)
        {
            _ = hero.set_targetable(false);
        }
        hero.ignoreDetection = true;
    }

    public void RemoveClient(string clientId)
    {
        this.VerifyGameThread();
        this.clientIds.Remove(clientId);
        this.ReleaseHero(clientId);
    }

    private void ReleaseHero(string clientId)
    {
        if (this.heroes.TryGetValue(clientId, out var hero))
        {
            try
            {
                try
                {
                    if (!this.disposed)
                    {
                        this.DisableCombat(hero);
                    }
                }
                finally
                {
                    hero.Dispose();
                }
            }
            finally
            {
                // Keep lookup available until native disposal callbacks finish.
                this.heroes.Remove(clientId);
            }
        }
    }

    private void ClearHeroes()
    {
        List<Exception>? failures = null;
        foreach (var id in this.heroes.Keys.ToArray())
        {
            try
            {
                this.ReleaseHero(id);
            }
            catch (Exception error)
            {
                (failures ??= []).Add(error);
            }
        }
        if (failures != null)
        {
            throw new AggregateException("Client hero cleanup failed.", failures);
        }
    }

    public void Dispose()
    {
        this.VerifyGameThread();
        if (this.disposed)
        {
            return;
        }
        this.disposed = true;
        try
        {
            this.ClearHeroes();
        }
        finally
        {
            this.clientIds.Clear();
            this.game = null;
            this.entryLevel = null;
            this.NativeHero = null;
        }
    }

    private void VerifyActive()
    {
        this.VerifyGameThread();
        ObjectDisposedException.ThrowIf(this.disposed, this);
    }

    private void VerifyGameThread()
    {
        var currentThreadDiffersFromGameThread = Thread.CurrentThread != this.gameThread;
        if (currentThreadDiffersFromGameThread)
        {
            throw new InvalidOperationException("Client heroes must be accessed on the server game thread.");
        }
    }
}
