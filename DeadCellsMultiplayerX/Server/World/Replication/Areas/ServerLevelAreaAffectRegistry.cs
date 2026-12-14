namespace DeadCellsMultiplayerX.Server.World.Replication.Areas;

using dc.hl.types;
using dc.tool;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Gameplay.Levels;
using Serilog;

/// <summary>
/// 服务端动态 LevelAreaAffect 登记与快照采集
/// </summary>
internal sealed class ServerLevelAreaAffectRegistry : IDisposable
{
    private bool disposed;

    internal ServerLevelAreaAffectRegistry() => Hook_LevelAreaAffect.init += this.RegisterArea;

    public void Dispose()
    {
        this.disposed = true;
        Hook_LevelAreaAffect.init -= this.RegisterArea;
        this.registered.Clear();
    }

    private void RegisterArea(Hook_LevelAreaAffect.orig_init orig, LevelAreaAffect self, int x, int y, double durationS, int a, double aDurationS, double aValue, ArrayObj affixes)
    {
        orig(self, x, y, durationS, a, aDurationS, aValue, affixes);
        if (!this.disposed)
        {
            this.Register(self);
        }
    }

    private const int MAX_ENTRIES = 512;

    private static readonly ILogger Logger = Log.ForContext("SourceContext", "ServerLevelAreaAffectRegistry");

    private readonly HashSet<LevelAreaAffect> registered = [];

    /// <summary>
    /// 登记一个运行时创建的动态区域
    /// </summary>
    private void Register(LevelAreaAffect affect)
    {
        this.registered.Add(affect);

        var registeredCountAtMost4096 = this.registered.Count <= 4096;
        if (registeredCountAtMost4096)
        {
            return;
        }

        this.CollectDead();
        Logger.Warning(
            "LevelAreaAffect registry overflow: count={Count}", this.registered.Count);
    }

    /// <summary>
    /// 采集当前仍然存活的动态区域快照
    /// </summary>
    public List<LevelAreaAffectState> Collect(long serverTimeMs)
    {
        var result = new List<LevelAreaAffectState>();
        var registeredIsEmpty = this.registered.Count == 0;
        if (registeredIsEmpty)
        {
            return result;
        }

        var serverSec = serverTimeMs / 1000.0;
        HashSet<AreaAffectKey> seen = [];
        List<LevelAreaAffect>? stale = null;

        foreach (var affect in this.registered)
        {
            var levelIsMissingOrFramesIsNonpositive = affect.level == null || affect.frames <= 0.0;
            if (levelIsMissingOrFramesIsNonpositive)
            {
                (stale ??= []).Add(affect);
                continue;
            }

            var resultCountAtLeastMaxEntries = result.Count >= MAX_ENTRIES;
            if (resultCountAtLeastMaxEntries)
            {
                break;
            }

            var level = GameLevels.KeyOf(affect.level);
            var key = new AreaAffectKey(level, affect.cx, affect.cy, affect.a);
            var isUnresolvedOrDuplicateArea = !level.IsValid || !seen.Add(key);
            if (isUnresolvedOrDuplicateArea)
            {
                continue;
            }

            result.Add(new LevelAreaAffectState
            {
                LevelId = level.LevelId,
                SubLevelIndex = level.SubLevelIndex,
                Cx = affect.cx,
                Cy = affect.cy,
                A = affect.a,
                ADurationS = affect.aDurationS,
                AValue = affect.aValue,
                RemainingSec = affect.frames / 60.0,
                ServerTimeSec = serverSec,
                Affixes = CollectAffixes(affect.affixes),
            });
        }

        if (stale != null)
        {
            foreach (var affect in stale)
            {
                this.registered.Remove(affect);
            }
        }

        return result;
    }

    private void CollectDead()
        => this.registered.RemoveWhere(static affect => affect.level == null || affect.frames <= 0);

    private static List<string> CollectAffixes(ArrayObj? affixes)
    {
        var result = new List<string>();
        if (affixes == null)
        {
            return result;
        }

        for (var i = 0; i < affixes.length; i++)
        {
            string? value = affixes.getDyn(i)?.ToString();
            if (!string.IsNullOrEmpty(value))
            {
                result.Add(value);
            }
        }

        return result;
    }
}
