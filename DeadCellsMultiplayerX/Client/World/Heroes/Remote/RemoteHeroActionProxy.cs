namespace DeadCellsMultiplayerX.Client.World.Heroes.Remote;

using dc.en.hero;
using dc.pr;
using DeadCellsMultiplayerX.Client.Overrides.ActiveSkills;
using DeadCellsMultiplayerX.Client.Overrides.Weapons;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Utilities;
using Serilog;

internal sealed class RemoteHeroActionProxy : IDisposable
{
    private static readonly ILogger Logger =
        Log.ForContext("SourceContext", "RemoteHeroActionProxy");

    private bool disposed;

    private RemoteHeroActionProxy(Beheaded hero, string ownerGuid)
    {
        this.Hero = hero;
        this.OwnerGuid = ownerGuid;
        this.LevelKey = LevelUtils.KeyOf(hero._level);
        this.Inventory = new HeroInventory(hero);
    }

    public Beheaded Hero { get; }

    public string OwnerGuid { get; }

    public HeroInventory Inventory { get; }

    public ClientWeaponsManager Weapons => (ClientWeaponsManager)this.Hero.weaponsManager;
    public ClientActiveSkillsManager Skills => (ClientActiveSkillsManager)this.Hero.activeSkillsManager;

    public bool IsAlive => !this.disposed && !this.Hero.destroyed;

    public LevelKey LevelKey { get; }

    public void SetPlaceholderVitals(int life = 9999)
    {
        if (this.disposed || this.Hero.destroyed)
        {
            return;
        }

        this.Hero.maxLife = life;
        this.Hero.life = life;
    }

    public bool MatchesLevel(Level? level)
    {
        if (level == null || !this.IsAlive)
        {
            return false;
        }

        if (!ReferenceEquals(this.Hero._level, level))
        {
            return false;
        }

        return LevelUtils.Matches(level, this.LevelKey);
    }

    public void SetTransform(
        int cx, int cy, double xr, double yr, int dir, double dx, double dy)
    {
        if (!this.IsAlive)
        {
            return;
        }
        this.Hero.setPosCase(cx, cy, xr, yr);
        this.Hero.dir = dir;
        this.Hero.dx = dx;
        this.Hero.dy = dy;
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        this.Weapons.CloseSynchronization();
        this.Skills.CloseSynchronization();

        List<Exception>? errors = null;
        try
        {
            this.Weapons.killEntities();
        }
        catch (Exception ex)
        {
            (errors ??= []).Add(ex);
        }
        try
        {
            this.Skills.killEntities();
        }
        catch (Exception ex)
        {
            (errors ??= []).Add(ex);
        }

        try
        {
            HeroProxyFactory.DisposeClient(this.Hero);
        }
        catch (Exception ex)
        {
            (errors ??= []).Add(ex);
        }
        if (errors != null)
        {
            throw new AggregateException("Replay proxy cleanup failed", errors);
        }
        Logger.Information("RemoteHeroActionProxy disposed: owner={Owner}", this.OwnerGuid);
    }

    public static RemoteHeroActionProxy? CreateClient(
        Game? game,
        Level? level,
        string ownerGuid)
    {
        if (game == null || level == null || game.hero?.spr == null)
        {
            return null;
        }
        var hero = new Beheaded(game);
        try
        {
            hero.weaponsManager = new ClientWeaponsManager(hero);
            hero.activeSkillsManager = new ClientActiveSkillsManager(hero);
            HeroProxyFactory.InitializeClient(hero, level, game.hero);
            return new RemoteHeroActionProxy(hero, ownerGuid);
        }
        catch (Exception initializationError)
        {
            try
            {
                HeroProxyFactory.DisposeClient(hero);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException(initializationError, cleanupError);
            }
            throw;
        }
    }
}
