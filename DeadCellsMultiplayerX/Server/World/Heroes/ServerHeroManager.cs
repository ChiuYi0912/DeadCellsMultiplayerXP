namespace DeadCellsMultiplayerX.Server.World.Heroes;

using dc;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Utilities;
using DeadCellsMultiplayerX.Server.World.Heroes.Replication;
using DeadCellsMultiplayerX.Server.World.Replication.Frames;

/// <summary>Owns each connected client's unique Hero for one server world.</summary>
internal sealed class ServerHeroManager : IDisposable
{
    private const long StaleStateMs = 2000;
    private readonly Thread gameThread = Thread.CurrentThread;
    private readonly HashSet<string> clientIds;
    private readonly Dictionary<string, ServerHero> heroes;
    private Game? game;
    private Level? entryLevel;
    private bool disposed;

    public ServerHeroManager(IReadOnlyCollection<string> clientIds, int clientCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(clientCount);
        this.clientIds = new HashSet<string>(clientCount, StringComparer.Ordinal);
        this.heroes = new Dictionary<string, ServerHero>(clientCount, StringComparer.Ordinal);
        foreach (var id in clientIds)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            this.clientIds.Add(id);
        }
    }

    public int ClientCount => this.clientIds.Count;
    public IReadOnlyCollection<ServerHero> Heroes => this.heroes.Values;

    public void Initialize(Game game, Level entryLevel)
    {
        this.VerifyActive();

        this.game = game;
        this.entryLevel = entryLevel;

        foreach (var id in this.clientIds.ToArray())
        {
            this.VerifyActive();
            if (this.clientIds.Contains(id) && !this.heroes.ContainsKey(id))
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
        if (this.game != null)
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
        if (this.disposed || !this.clientIds.Contains(clientId))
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

    public bool TryGet(Entity entity, out ServerHero hero)
    {
        this.VerifyGameThread();
        foreach (var candidate in this.heroes.Values)
        {
            if (ReferenceEquals(candidate.Entity, entity))
            {
                hero = candidate;
                return true;
            }
        }
        hero = null!;
        return false;
    }

    public bool SyncHeroScope(ServerHero hero, Level level, PosVector position, int generation)
    {
        this.VerifyActive();
        if (generation < 0 || generation < hero.HeroGeneration)
        {
            return false;
        }
        if (!hero.MatchesLevel(level) || (hero.HeroGeneration >= 0 && generation != hero.HeroGeneration))
        {
            var game = this.game ?? throw new InvalidOperationException("Client heroes are not initialized.");
            hero.ChangeLevel(game, level, position.CX, position.CY);
        }
        hero.SetHeroGeneration(generation);
        return true;
    }

    public void Sync(ClientFrameCollector frames, long nowMs)
    {
        this.VerifyActive();
        var game = this.game ?? throw new InvalidOperationException("Client heroes are not initialized.");
        this.NeutralizeServerHero(game);
        foreach (var hero in this.heroes.Values.ToArray())
        {
            if (this.disposed)
            {
                return;
            }
            if (!this.heroes.TryGetValue(hero.OwnerGuid, out var current) || !ReferenceEquals(current, hero))
            {
                continue;
            }
            if (!frames.TryGetHeroState(hero.OwnerGuid, out var state))
            {
                if (hero.LastStateMs > 0 && nowMs - hero.LastStateMs > StaleStateMs)
                {
                    hero.DisableCombat();
                }
                continue;
            }
            if (state.Pos == null)
            {
                continue;
            }
            var level = LevelUtils.ResolveLevel(game, state.LevelId, state.SubLevelIndex);
            if (level == null)
            {
                hero.DisableCombat();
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
            var combat = ServerHeroStateMirror.SyncFromSnapshot(hero, state);
            if (!hero.IsAlive)
            {
                continue;
            }
            hero.UpdateCombat(level, state.Life, state.MaxLife, state.IsDead, combat, nowMs);
        }
    }

    private void NeutralizeServerHero(Game game)
    {
        var hero = game.hero;
        if (hero == null || hero.destroyed || this.TryGet(hero, out _))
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
                hero.Dispose();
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
        }
    }

    private void VerifyActive()
    {
        this.VerifyGameThread();
        ObjectDisposedException.ThrowIf(this.disposed, this);
    }

    private void VerifyGameThread()
    {
        if (Thread.CurrentThread != this.gameThread)
        {
            throw new InvalidOperationException("Client heroes must be accessed on the server game thread.");
        }
    }
}
