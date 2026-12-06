namespace DeadCellsMultiplayerX.Engine.Hooks.Shared;

using dc.en;
using dc.pr;

internal sealed class HeroContextScope : IDisposable
{
    [ThreadStatic]
    private static int depth;

    [ThreadStatic]
    private static Game? activeGame;

    [ThreadStatic]
    private static Hero? previousHero;

    [ThreadStatic]
    private static ViewportSnapshot viewportSnapshot;

    private readonly bool owner;
    private bool disposed;

    private HeroContextScope(bool owner) => this.owner = owner;

    /// <summary>
    /// 在指定 Hero 上下文中执行；game 为空或已在嵌套作用域内时直接返回空句柄。
    /// </summary>
    public static IDisposable Enter(Game? game, Hero? hero, bool centerViewportOnHero = false)
    {
        if (game == null || depth > 0)
        {
            return new HeroContextScope(false);
        }

        activeGame = game;
        previousHero = game.hero;

        if (hero != null && !ReferenceEquals(previousHero, hero))
        {
            game.hero = hero;
        }

        viewportSnapshot = ViewportSnapshot.Capture(hero);
        if (centerViewportOnHero)
        {
            viewportSnapshot.CenterOnHero(hero);
        }
        else
        {
            viewportSnapshot.FitViewportToLevel(hero);
        }

        depth = 1;
        return new HeroContextScope(true);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        if (!this.owner || depth == 0)
        {
            return;
        }

        depth = 0;

        viewportSnapshot.Restore();
        viewportSnapshot = default;

        activeGame?.hero = previousHero;

        activeGame = null;
        previousHero = null;
    }

    private struct ViewportSnapshot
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
            if (this.viewport == null || hero?._level?.map is not { } map)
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
                this.viewport.y = (hero.cy + hero.yr) * 24.0 - hero.hei * 0.5;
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
    }
}
