namespace DeadCellsMultiplayerX.Client.World.Heroes.Remote;

using dc.en.hero;
using dc.pr;
using DeadCellsMultiplayerX.Client.Overrides.ActiveSkills;
using DeadCellsMultiplayerX.Client.Overrides.Weapons;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Utilities;
using HaxeProxy.Runtime;

internal sealed class RemoteHeroProxy : IDisposable
{
    private bool disposed;

    public Beheaded Hero { get; }

    public string OwnerGuid { get; }

    public HeroInventory Inventory { get; }

    public ClientWeaponsManager Weapons => (ClientWeaponsManager)this.Hero.weaponsManager;
    public ClientActiveSkillsManager Skills => (ClientActiveSkillsManager)this.Hero.activeSkillsManager;

    public bool IsAlive => !this.disposed && !this.Hero.destroyed;

    public LevelKey LevelKey { get; }

    private RemoteHeroProxy(Beheaded hero, string ownerGuid)
    {
        this.Hero = hero;
        this.OwnerGuid = ownerGuid;
        this.LevelKey = LevelUtils.KeyOf(hero._level);
        this.Inventory = new HeroInventory(hero);
    }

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



    public static RemoteHeroProxy? CreateClient(Game? game, Level? level, string ownerGuid)
    {
        if (game == null || level == null || game.hero?.spr == null)
        {
            return null;
        }

        return new RemoteHeroProxy(CreateBeheaded(game, level), ownerGuid);
    }

    private static Beheaded CreateBeheaded(Game game, Level level)
    {
        var hero = new Beheaded(game);
        hero.weaponsManager = new ClientWeaponsManager(hero);
        hero.activeSkillsManager = new ClientActiveSkillsManager(hero);

        hero.init();
        hero._level = level;
        hero._targetable = false;
        hero._team = level.teamHero;

        hero.createAttackSource();
        hero.createAttackTarget();

        hero.life = 1000;
        hero.maxLife = 1000;


        hero.initGfx();
        hero.spr.get_anim().removeAllStateAnims();

        hero.heroHead.init(level, null, Ref<bool>.In(false));
        hero.heroHead.hero = hero;
        hero.setHeadDepth(dc.Const.Class.DP_ROOM_MAIN_HERO);

        hero.visible = false;
        hero.spr.visible = false;

        return hero;
    }

    public static void DisposeProxy(Beheaded hero)
    {
        if (hero == null)
        {
            return;
        }
        HeroProxyFactory.DestroyPowers(hero);

        if (hero._level != null && !hero.destroyed)
        {
            hero.destroy();
        }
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

        DisposeProxy(this.Hero);
    }
}
