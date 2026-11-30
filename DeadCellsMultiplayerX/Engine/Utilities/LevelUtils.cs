namespace DeadCellsMultiplayerX.Engine.Utilities;

using dc.pr;
using DeadCellsMultiplayerX.Contracts.Entities;

internal static class LevelUtils
{
    public static int GetSubLevelIndex(this Level lvl, Game? game = null)
    {
        game ??= lvl.game;

        var subLevelId = 0;

        for (var i = 0; i < game.subLevels.length; i++)
        {
            if ((Level)game.subLevels.getDyn(i) == lvl)
            {
                subLevelId = i;
            }
        }
        return subLevelId;
    }

    public static bool ContainsSubLevel(Game game, Level level)
    {
        var subLevels = game.subLevels;
        if (subLevels == null)
        {
            return false;
        }

        for (var i = 0; i < subLevels.length; i++)
        {
            if (subLevels.getDyn(i) is Level loaded && loaded.HashlinkPointer == level.HashlinkPointer)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Stable key for a level instance.
    /// </summary>
    public static LevelKey KeyOf(Level? level)
        => level == null
            ? default
            : new LevelKey(
                level.map?.id?.ToString() ?? string.Empty,
                level.GetSubLevelIndex());

    /// <summary>
    /// 判断 Level 是否匹配稳定 key。
    /// </summary>
    public static bool Matches(Level? level, LevelKey key)
    {
        if (level == null)
        {
            return false;
        }

        return (level.map?.id?.ToString() ?? string.Empty) == key.LevelId
            && level.GetSubLevelIndex() == key.SubLevelIndex;
    }

    /// <summary>
    /// 按 level id 和子关卡索引查找本地 Level
    /// </summary>
    public static Level? ResolveLevel(
        Game? game, string levelId, int subLevelIndex)
    {
        if (game == null)
        {
            return null;
        }

        var current = game.curLevel;
        if (Matches(current, levelId, subLevelIndex))
        {
            return current;
        }

        var subLevels = game.subLevels;
        if (subLevels == null)
        {
            return null;
        }

        for (var i = 0; i < subLevels.length; i++)
        {
            if (subLevels.getDyn(i) is Level level
                && Matches(level, levelId, subLevelIndex))
            {
                return level;
            }
        }

        return null;
    }

    /// <summary>
    /// 判断 Level 是否匹配 level id 和子关卡索引
    /// </summary>
    public static bool Matches(
        Level? level, string levelId, int subLevelIndex)
    {
        if (level == null)
        {
            return false;
        }

        return (level.map?.id?.ToString() ?? string.Empty) == levelId
            && level.GetSubLevelIndex() == subLevelIndex;
    }

}
