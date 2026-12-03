namespace DeadCellsMultiplayerX.Engine.Utilities;

using System.Runtime.CompilerServices;
using dc.hl.types;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Entities;

internal static class LevelUtils
{
    private static readonly ConditionalWeakTable<ArrayObj, Dictionary<nint, int>> SubLevelIndices = [];

    public static void CaptureSubLevelIndices(Game? game)
    {
        var levels = game?.subLevels;
        if (levels != null)
        {
            SubLevelIndices.AddOrUpdate(levels, CollectSubLevelIndices(levels));
        }
    }

    public static int GetSubLevelIndex(this Level? level, Game? game = null)
    {
        if (level == null)
        {
            return -1;
        }

        var levels = (game ?? level.game)?.subLevels;
        if (levels == null)
        {
            return -1;
        }

        // A loaded save can expose its level list before any transition constructor runs.
        var indices = SubLevelIndices.GetValue(levels, CollectSubLevelIndices);
        var pointer = level.HashlinkPointer;
        return indices.TryGetValue(pointer, out var index)
            && index < levels.length
            && levels.getDyn(index) is Level registered
            && registered.HashlinkPointer == pointer
            ? index
            : -1;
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
    public static LevelKey KeyOf(Level? level, Game? game = null)
        => new(level?.map?.id?.ToString() ?? string.Empty, level.GetSubLevelIndex(game));

    /// <summary>Returns a key only when the entity's level is the active native level.</summary>
    public static LevelKey KeyOfActiveLevel(Game? game, Level? level)
    {
        var active = game?.curLevel;
        return active != null && level != null && active.HashlinkPointer == level.HashlinkPointer
            ? KeyOf(active, game)
            : new LevelKey(string.Empty, -1);
    }

    /// <summary>
    /// 判断 Level 是否匹配稳定 key。
    /// </summary>
    public static bool Matches(Level? level, LevelKey key)
        => Matches(level, key.LevelId, key.SubLevelIndex);

    /// <summary>
    /// 按 level id 和子关卡索引查找本地 Level
    /// </summary>
    public static Level? ResolveLevel(
        Game? game, string levelId, int subLevelIndex)
    {
        var levels = game?.subLevels;
        if (levels == null || subLevelIndex < 0 || subLevelIndex >= levels.length)
        {
            return null;
        }

        return levels.getDyn(subLevelIndex) is Level level
            && string.Equals(level.map?.id?.ToString(), levelId, StringComparison.Ordinal)
            ? level
            : null;
    }

    /// <summary>
    /// 判断 Level 是否匹配 level id 和子关卡索引
    /// </summary>
    public static bool Matches(
        Level? level, string levelId, int subLevelIndex)
    {
        return level != null && subLevelIndex >= 0
            && level.map?.id?.ToString() == levelId
            && level.GetSubLevelIndex() == subLevelIndex;
    }

    private static Dictionary<nint, int> CollectSubLevelIndices(ArrayObj levels)
    {
        var indices = new Dictionary<nint, int>(levels.length);
        for (var index = 0; index < levels.length; index++)
        {
            if (levels.getDyn(index) is Level level)
            {
                indices[level.HashlinkPointer] = index;
            }
        }

        return indices;
    }
}
