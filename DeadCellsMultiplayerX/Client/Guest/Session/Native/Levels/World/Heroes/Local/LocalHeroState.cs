namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Heroes.Local;

using dc.en;
using dc.pr;
using DeadCellsMultiplayerX.Gameplay.Levels;

/// <summary>Read-only local hero observations. Capturing never changes native game state.</summary>
internal sealed class LocalHeroState
{
    public bool HasHero { get; private set; }
    public bool IsAlive { get; private set; }
    public bool InCinematic { get; private set; }
    public string CurrentLevelId { get; private set; } = string.Empty;
    public int SubLevelIndex { get; private set; } = -1;
    public bool InSubLevel => this.SubLevelIndex > 0;

    internal void Capture(Game? game, Hero? hero, bool allowLevelFallback)
    {
        this.HasHero = hero != null && !hero.destroyed;
        this.IsAlive = this.HasHero && hero is { life: > 0 };
        this.InCinematic = game?.hasCinematic() ?? false;

        var level = hero?._level ?? (allowLevelFallback ? game?.curLevel : null);
        var key = GameLevels.KeyOfActiveLevel(game, level);
        if (!key.IsValid)
        {
            this.CurrentLevelId = string.Empty;
            this.SubLevelIndex = -1;
            return;
        }

        this.CurrentLevelId = key.LevelId;
        this.SubLevelIndex = key.SubLevelIndex;
    }
}
