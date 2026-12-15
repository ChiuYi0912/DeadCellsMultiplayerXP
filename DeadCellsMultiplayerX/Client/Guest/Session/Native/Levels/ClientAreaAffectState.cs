namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels;

using dc.hl.types;
using dc.pr;
using dc.tool;
using DeadCellsMultiplayerX.Client.Guest.Session.Rpc;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Levels;
using ModCore.Utilities;
using Serilog;

/// <summary>
/// 客户端动态 LevelAreaAffect 快照镜像
/// </summary>
internal sealed class ClientAreaAffectState : IDisposable
{
    private const int MAX_ENTRIES = 512;
    private const double AREA_FPS = 60.0;

    private static readonly ILogger Logger =
        Log.ForContext("SourceContext", "ClientAreaAffectState");

    private readonly GuestClockSync clock;
    private readonly HookGroup hooks = new();
    private int generation;

    internal ClientAreaAffectState(GuestClockSync clock)
    {
        this.clock = clock;
        this.hooks.Subscribe(
            () => Hook_LevelAreaAffect.init += this.InitializeArea,
            () => Hook_LevelAreaAffect.init -= this.InitializeArea);

        this.hooks.Subscribe(
            () => Hook_LevelAreaAffect.applyAnotherAffect += this.AddAffect,
            () => Hook_LevelAreaAffect.applyAnotherAffect -= this.AddAffect);
    }

    /// <summary>
    /// 服务端快照接管的区域
    /// </summary>
    private readonly Dictionary<AreaAffectKey, LevelAreaAffect> owned = [];
    private int lastEpoch = int.MinValue;
    private bool disposed;

    /// <summary>
    /// 当前是否正在应用服务端快照
    /// </summary>
    private bool applyingServer;

    /// <summary>
    /// 应用世界帧中的服务端区域快照
    /// </summary>
    internal void ReadFrame(WorldFrame frame)
    {
        if (this.disposed || frame == null)
        {
            return;
        }

        if (!double.IsFinite(frame.ServerTimeMs))
        {
            return;
        }

        var frameEpochDiffersFromLastEpoch = frame.Epoch != this.lastEpoch;
        if (frameEpochDiffersFromLastEpoch)
        {
            this.lastEpoch = frame.Epoch;
            this.RemoveAllOwned();
        }

        var current = this.generation;
        var states = frame.AreaAffects;
        if (states == null || states.Count == 0)
        {
            this.RemoveAllOwned();
            return;
        }

        var game = Game.Class.ME;
        var gameIsMissing = game == null;
        if (gameIsMissing)
        {
            return;
        }

        var nowSec = this.clock.SyncedTimeMs / 1000.0;
        HashSet<AreaAffectKey> serverKeys = [];
        var count = Math.Min(states.Count, MAX_ENTRIES);

        for (var i = 0; i < count; i++)
        {
            if (this.disposed || current != this.generation)
            {
                return;
            }
            var state = states[i];
            if (state == null)
            {
                continue;
            }

            var level = GameLevels.ResolveLevel(
                game, state.LevelId, state.SubLevelIndex);
            if (level == null)
            {
                continue;
            }

            var age = nowSec - state.ServerTimeSec;
            var ageBelow0 = age < 0.0;
            if (ageBelow0)
            {
                age = 0.0;
            }

            var remainingSec = state.RemainingSec - age;
            var cannotWorldFrame = !double.IsFinite(remainingSec) || remainingSec <= 0.0;
            if (cannotWorldFrame)
            {
                continue;
            }

            var key = new AreaAffectKey(new(state.LevelId, state.SubLevelIndex), state.Cx, state.Cy, state.A);
            serverKeys.Add(key);

            this.owned.TryGetValue(key, out var affect);
            var shouldRemove = affect != null
                && (affect.level == null
                    || !ReferenceEquals(affect.level, level)
                    || affect.frames <= 0.0);
            if (shouldRemove)
            {
                this.owned.Remove(key);
                affect = null;
            }

            if (affect == null)
            {
                affect = FindDead(level);

                if (affect == null)
                {
                    affect = new LevelAreaAffect(level);
                    level.areaAffects?.push(affect);
                }
            }

            this.SyncAreaAffect(affect, level, state, remainingSec);
            // Native init can close the world before this new affect becomes owned.
            if (this.disposed || current != this.generation)
            {
                Clear(affect);
                return;
            }
            this.owned[key] = affect;
        }

        this.RemoveMissingOwned(serverKeys);
    }

    /// <summary>
    /// 关闭区域镜像并释放本世界拥有的原生区域
    /// </summary>
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }
        this.disposed = true;
        this.hooks.Dispose();
        this.Reset();
    }

    internal void Reset()
    {
        this.generation++;
        this.lastEpoch = int.MinValue;
        this.RemoveAllOwned();
    }

    private void InitializeArea(Hook_LevelAreaAffect.orig_init orig, LevelAreaAffect self, int x, int y, double durationS, int a, double aDurationS, double aValue, ArrayObj affixes)
    {
        if (!this.applyingServer)
        {
            return;
        }

        orig(self, x, y, durationS, a, aDurationS, aValue, affixes);
    }

    private void AddAffect(Hook_LevelAreaAffect.orig_applyAnotherAffect orig, LevelAreaAffect self, double a, int aDurationS, double aValue, double affixes, ArrayObj prev)
    {
        if (!this.applyingServer)
        {
            return;
        }

        orig(self, a, aDurationS, aValue, affixes, prev);
    }

    private void SyncAreaAffect(
        LevelAreaAffect affect,
        Level level,
        LevelAreaAffectState state,
        double remainingSec)
    {
        this.applyingServer = true;
        try
        {
            var sameArea = ReferenceEquals(affect.level, level)
                && affect.cx == state.Cx
                && affect.cy == state.Cy
                && affect.a == state.A
                && affect.frames > 0.0;

            if (sameArea)
            {
                affect.frames = remainingSec * AREA_FPS;
                affect.aDurationS = state.ADurationS;
                affect.aValue = state.AValue;
                return;
            }

            affect.init(
                state.Cx, state.Cy, remainingSec, state.A,
                state.ADurationS, state.AValue, BuildAffixes(state.Affixes));
        }
        catch (Exception ex)
        {
            Logger.Warning(ex,
                "Apply LevelAreaAffect failed: level={Level} cx={Cx} cy={Cy} a={A}",
                state.LevelId, state.Cx, state.Cy, state.A);
        }
        finally
        {
            this.applyingServer = false;
        }
    }

    private void RemoveMissingOwned(HashSet<AreaAffectKey> serverKeys)
    {
        List<AreaAffectKey>? stale = null;

        foreach (var key in this.owned.Keys)
        {
            if (serverKeys.Contains(key))
            {
                continue;
            }

            (stale ??= []).Add(key);
        }

        if (stale == null)
        {
            return;
        }

        foreach (var key in stale)
        {
            if (this.owned.Remove(key, out var affect))
            {
                Clear(affect);
            }
        }
    }

    private void RemoveAllOwned()
    {
        var previous = this.owned.Values.ToArray();
        this.owned.Clear();
        foreach (var affect in previous)
        {
            Clear(affect);
        }

    }

    private static void Clear(LevelAreaAffect affect)
    {
        try
        {
            var hasLevel = affect.level != null;
            if (hasLevel)
            {
                affect.setDurationS(0.0);
            }
        }
        catch
        {
            // 区域所在 Level 已经卸载时忽略
        }
    }

    private static LevelAreaAffect? FindDead(Level level)
    {
        var list = level.areaAffects;
        if (list == null)
        {
            return null;
        }

        for (var i = 0; i < list.length; i++)
        {
            var affect = HashlinkValues.ToObject<LevelAreaAffect>(list.getDyn(i));
            var affectIsMissingOrFramesIsPositive = affect == null || affect!.frames > 0.0;
            if (affectIsMissingOrFramesIsPositive)
            {
                continue;
            }

            if (!ReferenceEquals(affect!.level, level))
            {
                continue;
            }

            return affect;
        }

        return null;
    }

    private static ArrayObj BuildAffixes(List<string>? affixes)
    {
        var result = (ArrayObj)ArrayUtils.CreateDyn().array;
        if (affixes == null)
        {
            return result;
        }

        foreach (var affix in affixes)
        {
            if (!string.IsNullOrEmpty(affix))
            {
                result.push(affix.AsHaxeString());
            }
        }

        return result;
    }
}
