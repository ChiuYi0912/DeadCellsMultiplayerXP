namespace DeadCellsMultiplayerX.Gameplay.Levels;

using dc.pr;
using DeadCellsMultiplayerX.Contracts.Entities;

internal static class GameLevels
{
    public static IEnumerable<Level> Loaded(Game? game)
    {
        var levels = game?.subLevels;
        if (levels == null)
        {
            yield break;
        }
        for (var i = 0; i < levels.length; i++)
        {
            if (levels.getDyn(i) is Level level)
            {
                yield return level;
            }
        }
    }

    public static Level? At(Game? game, int index)
    {
        var levels = game?.subLevels;
        return levels != null && (uint)index < (uint)levels.length ? levels.getDyn(index) as Level : null;
    }

    public static int GetSubLevelIndex(this Level? level, Game? game = null)
    {
        var levels = (level?.game ?? game)?.subLevels;
        if (level == null || levels == null)
        {
            return -1;
        }
        var pointer = level.HashlinkPointer;
        for (var i = 0; i < levels.length; i++)
        {
            var hasCandidateAndHashlinkPointerMatchesPointer = levels.getDyn(i) is Level candidate && candidate.HashlinkPointer == pointer;
            if (hasCandidateAndHashlinkPointerMatchesPointer)
            {
                return i;
            }
        }
        return -1;
    }

    public static LevelKey KeyOf(Level? level, Game? game = null)
        => new(level?.map?.id?.ToString() ?? string.Empty, level.GetSubLevelIndex(game));

    public static LevelKey KeyOfActiveLevel(Game? game, Level? level)
        => level != null && game?.curLevel?.HashlinkPointer == level.HashlinkPointer
            ? KeyOf(level, game) : new LevelKey(string.Empty, -1);

    public static Level? ResolveLevel(Game? game, string levelId, int subLevelIndex)
    {
        var level = At(game, subLevelIndex);
        return level?.map?.id?.ToString() == levelId ? level : null;
    }

    public static bool Matches(Level? level, LevelKey key)
        => Matches(level, key.LevelId, key.SubLevelIndex);

    public static bool Matches(Level? level, string levelId, int subLevelIndex)
        => level != null && ResolveLevel(level.game, levelId, subLevelIndex)?.HashlinkPointer == level.HashlinkPointer;
}
