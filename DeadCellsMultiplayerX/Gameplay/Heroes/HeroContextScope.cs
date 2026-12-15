namespace DeadCellsMultiplayerX.Gameplay.Heroes;

using dc.en;
using dc.pr;

internal sealed class HeroContextScope : IDisposable
{
    [ThreadStatic]
    private static HeroContextScope? current;

    private readonly Game game;
    private readonly Hero? previousHero;
    private readonly Hero? fallbackHero;
    private readonly HeroContextScope? previousScope;
    private readonly bool centerViewportOnHero;
    private readonly bool adjustViewport;
    private Hero? scopedHero;
    private ViewportSnapshot viewportSnapshot;
    private bool disposed;

    private HeroContextScope(Game game, Hero? hero, Hero? fallbackHero, bool centerViewportOnHero, bool adjustViewport = true)
    {
        this.game = game;
        this.previousHero = game.hero;
        this.fallbackHero = fallbackHero ?? this.previousHero;
        this.previousScope = current;
        this.centerViewportOnHero = centerViewportOnHero;
        this.adjustViewport = adjustViewport;
        current = this;
        try
        {
            this.SetHero(hero);
        }
        catch
        {
            this.Dispose();
            throw;
        }
    }

    public static HeroContextScope? Enter(Game? game, Hero? hero, bool centerViewportOnHero = false)
        => game == null || current != null
            ? null
            : new HeroContextScope(game, hero, null, centerViewportOnHero);

    internal static HeroContextScope EnterMobUpdate(Game game, Hero? hero, Hero? nativeHero, bool adjustViewport)
        => new(game, hero, nativeHero, centerViewportOnHero: false, adjustViewport: adjustViewport);

    internal void SetHero(Hero? hero)
    {
        var disposedOrNotCurrentMatchesInstance = this.disposed || !ReferenceEquals(current, this);
        if (disposedOrNotCurrentMatchesInstance)
        {
            return;
        }

        var target = hero ?? this.fallbackHero;
        var didScopedHeroChange = this.game.hero?.HashlinkPointer != target?.HashlinkPointer;
        if (didScopedHeroChange)
        {
            this.game.hero = target;
        }

        var previousScopedHero = this.scopedHero;
        this.scopedHero = hero;
        var cannotSetHero = !this.adjustViewport || previousScopedHero?.HashlinkPointer == hero?.HashlinkPointer;
        if (cannotSetHero)
        {
            return;
        }

        this.viewportSnapshot.Restore();
        this.viewportSnapshot = ViewportSnapshot.Capture(hero);
        if (this.centerViewportOnHero)
        {
            this.viewportSnapshot.CenterOnHero(hero);
        }
        else
        {
            this.viewportSnapshot.FitViewportToLevel(hero);
        }
    }

    internal IDisposable FitViewportForMob()
    {
        var hero = this.scopedHero;
        var snapshot = ViewportSnapshot.Capture(hero);
        snapshot.FitViewportToLevel(hero);
        return snapshot;
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        current = this.previousScope;
        try
        {
            this.viewportSnapshot.Restore();
        }
        finally
        {
            this.game.hero = this.previousHero;
        }
    }

    private struct ViewportSnapshot : IDisposable
    {
        private dc.Viewport? viewport;
        private double x;
        private double y;
        private int wid;
        private int hei;

        public static ViewportSnapshot Capture(Hero? hero)
        {
            var viewport = hero?._level?.viewport;
            if (viewport == null)
            {
                return default;
            }

            return new ViewportSnapshot
            {
                viewport = viewport,
                x = viewport.x,
                y = viewport.y,
                wid = viewport.wid,
                hei = viewport.hei,
            };
        }

        public readonly void FitViewportToLevel(Hero? hero)
        {
            if (this.viewport == null)
            {
                return;
            }
            var map = hero?._level?.map;
            if (map == null)
            {
                return;
            }

            this.viewport.x = map.wid * 12.0;
            this.viewport.y = map.hei * 12.0;
            this.viewport.wid = map.wid * 24;
            this.viewport.hei = map.hei * 24;
        }

        public readonly void CenterOnHero(Hero? hero)
        {
            if (this.viewport != null && hero != null)
            {
                this.viewport.x = (hero.cx + hero.xr) * 24.0;
                this.viewport.y = ((hero.cy + hero.yr) * 24.0) - (hero.hei * 0.5);
            }
        }

        public readonly void Restore()
        {
            if (this.viewport == null)
            {
                return;
            }

            this.viewport.x = this.x;
            this.viewport.y = this.y;
            this.viewport.wid = this.wid;
            this.viewport.hei = this.hei;
        }

        public readonly void Dispose() => this.Restore();
    }
}
