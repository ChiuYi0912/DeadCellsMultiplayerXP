namespace DeadCellsMultiplayerX.Client.World.Heroes.Remote;

using dc.en.hero;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Loadout;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Utilities;
using HaxeProxy.Runtime;

internal sealed class RemoteHeroProxy : IDisposable
{
    private readonly LevelKey levelKey;
    private readonly HeroInventory inventory;
    private uint? appliedLoadoutVersion;
    private bool disposed;

    public Beheaded Hero { get; }

    public bool IsAlive => !this.disposed && !this.Hero.destroyed;

    private RemoteHeroProxy(Beheaded hero)
    {
        this.Hero = hero;
        this.levelKey = LevelUtils.KeyOf(hero._level);
        this.inventory = new HeroInventory(hero);
    }

    public void SyncLoadout(PlayerLoadout? loadout, uint version)
    {
        if (loadout == null || this.appliedLoadoutVersion == version || !this.IsAlive)
        {
            return;
        }

        _ = this.inventory.EquipLoadout(loadout);
        if (this.IsAlive)
        {
            this.appliedLoadoutVersion = version;
        }
    }

    public bool MatchesWeapon(int slot, ItemRef? item)
        => item != null && this.IsAlive
            && HeroSyncNative.ResolveWeapon(this.Hero, slot, item.PermanentId, out var weapon) == HeroRejection.None
            && weapon != null && HeroSyncNative.MatchesIdentity(weapon.item, item);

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

        return LevelUtils.Matches(level, this.levelKey);
    }

    public void Follow(RemoteHero owner)
    {
        if (!owner.IsActive || !this.IsAlive)
        {
            return;
        }
        var (cx, cy, xr, yr, dir, dx, dy) = (owner.cx, owner.cy, owner.xr, owner.yr, owner.dir, owner.dx, owner.dy);
        this.Hero.setPosCase(cx, cy, xr, yr);
        this.Hero.dir = dir;
        this.Hero.dx = dx;
        this.Hero.dy = dy;
    }

    public static RemoteHeroProxy? CreateClient(Game? game, Level level)
    {
        if (game?.hero?.spr == null)
        {
            return null;
        }

        return new RemoteHeroProxy(CreateBeheaded(game, level));
    }

    private static Beheaded CreateBeheaded(Game game, Level level)
    {
        var hero = new Beheaded(game);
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

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        HeroProxyFactory.DisposeClient(this.Hero);
    }
}
