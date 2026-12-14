namespace DeadCellsMultiplayerX.Gameplay.Entities;

using System.Runtime.CompilerServices;
using dc;
using dc.hl.types;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine;
using Hashlink.Virtuals;
using ModCore.Utilities;

public static class AffectCodec
{
    private static readonly ConditionalWeakTable<Entity, Dictionary<AffectKey, double>> StartCache = [];

    public static List<AffectEntry> Collect(Entity entity, double snapSec, double baseFps)
    {
        var result = new List<AffectEntry>();
        var affects = entity.affects;
        if (affects == null)
        {
            return result;
        }

        var fps = baseFps > 0.0 && double.IsFinite(baseFps) ? baseFps : 60.0;

        var t0map = StartCache.GetOrCreateValue(entity);
        var seen = new HashSet<AffectKey>();

        for (var i = 0; i < affects.length; i++)
        {
            // 数组元素是 HashlinkSharp 的原始 HashlinkObject 代理 需要转成强类型代理
            var inner = HashlinkValues.ToObject<ArrayObj>(affects.array[i]);

            if (inner == null)
            {
                continue;
            }

            for (var j = 0; j < inner.length; j++)
            {
                var v = HashlinkValues.ToVirtual<virtual_a_t_uniqId_val_>(inner.array[j]);

                if (v == null)
                {
                    continue;
                }

                var key = new AffectKey(v.a, v.uniqId, v.val);
                seen.Add(key);

                if (!t0map.TryGetValue(key, out var t0))
                {
                    t0 = snapSec;
                    t0map[key] = t0;
                }

                var remainingSec = v.t / fps;

                result.Add(new AffectEntry
                {
                    OuterIndex = i,
                    InnerIndex = j,
                    A = v.a,
                    T = v.t,
                    UniqId = v.uniqId,
                    Val = v.val,
                    StartSec = t0,
                    EndSec = snapSec + remainingSec,
                    RemainingSec = remainingSec,
                    ServerTimeSec = snapSec,
                });
            }
        }

        // 清理
        var stale = new List<AffectKey>();
        foreach (var k in t0map.Keys)
        {
            if (!seen.Contains(k))
            {
                stale.Add(k);
            }
        }

        foreach (var k in stale)
        {
            t0map.Remove(k);
        }

        return result;
    }

    public static void UpsertActiveAffects(
        Entity entity,
        IEnumerable<AffectEntry> entries,
        double nowSec,
        double baseFps = 60.0)
    {
        if (!double.IsFinite(nowSec))
        {
            return;
        }

        var affects = entity.affects;
        if (affects == null)
        {
            return;
        }

        var fps = baseFps > 0.0 && double.IsFinite(baseFps) ? baseFps : 60.0;

        // 注入条目的 uniqId 也要占用本地序列 否则后续 setAffectS 会撞号
        var nextUniqId = entity.lastUniqId;

        foreach (var e in entries)
        {
            var uniqIdAtLeastNextUniqId = e.UniqId >= nextUniqId;
            if (uniqIdAtLeastNextUniqId)
            {
                nextUniqId = e.UniqId == int.MaxValue ? int.MaxValue : e.UniqId + 1;
            }

            var nowSecBelowStartSec = nowSec < e.StartSec;
            if (nowSecBelowStartSec)
            {
                continue;
            }

            var remainingFrames = e.RemainingAt(nowSec) * fps;
            var cannotUpsertActiveAffects = !double.IsFinite(remainingFrames) || remainingFrames <= 0.0;
            if (cannotUpsertActiveAffects)
            {
                continue;
            }

            while (affects.length <= e.OuterIndex)
            {
                affects.push((ArrayObj)ArrayUtils.CreateDyn().array);
            }

            var inner = HashlinkValues.ToObject<ArrayObj>(affects.array[e.OuterIndex]);
            if (inner == null)
            {
                inner = (ArrayObj)ArrayUtils.CreateDyn().array;
                affects.array[e.OuterIndex] = inner;
            }
            else
            {
                inner = CompactNulls(affects, e.OuterIndex, inner);
            }

            var value = new virtual_a_t_uniqId_val_
            {
                a = e.A,
                t = remainingFrames,
                uniqId = e.UniqId,
                val = e.Val
            };

            // 不能按 InnerIndex 用 null 占位 游戏 preUpdate 会直接解引用 .t
            var slot = FindSlot(inner, e, out _);
            var slotIsNonnegative = slot >= 0;
            if (slotIsNonnegative)
            {
                inner.array[slot] = value;
            }
            else
            {
                inner.push(value);
            }
        }

        var nextUniqIdExceedsLastUniqId = nextUniqId > entity.lastUniqId;
        if (nextUniqIdExceedsLastUniqId)
        {
            entity.lastUniqId = nextUniqId;
        }
    }

    /// <summary>
    /// 清空指定 outer index 的 affect 列表
    /// </summary>
    public static void ClearIndex(Entity entity, int outerIndex)
    {
        var affects = entity.affects;
        if (affects == null)
        {
            return;
        }

        var cannotClearIndex = outerIndex < 0 || outerIndex >= affects.length;
        if (cannotClearIndex)
        {
            return;
        }

        affects.array[outerIndex] = (ArrayObj)ArrayUtils.CreateDyn().array;
    }

    /// <summary>
    /// 移除指定 effect 类型的本地条目 服务端快照已经包含这些类型
    /// </summary>
    /// <param name="excludeIndexes">服务端快照接管的索引 不参与清理</param>
    public static void RemoveByAffectTypes(
        Entity entity,
        HashSet<int> types,
        HashSet<int>? excludeIndexes = null)
    {
        var affects = entity.affects;
        if (affects == null || types == null)
        {
            return;
        }

        var typesIsEmpty = types.Count == 0;
        if (typesIsEmpty)
        {
            return;
        }

        for (var i = 0; i < affects.length; i++)
        {
            var hasExcludeIndexesAndContainsI = excludeIndexes != null && excludeIndexes.Contains(i);
            if (hasExcludeIndexesAndContainsI)
            {
                continue;
            }

            var inner = HashlinkValues.ToObject<ArrayObj>(affects.array[i]);
            if (inner == null)
            {
                continue;
            }

            var lengthIsZero = inner.length == 0;
            if (lengthIsZero)
            {
                continue;
            }

            var rebuilt = (ArrayObj)ArrayUtils.CreateDyn().array;
            var changed = false;

            for (var j = 0; j < inner.length; j++)
            {
                var v = HashlinkValues.ToVirtual<virtual_a_t_uniqId_val_>(inner.array[j]);
                if (v == null)
                {
                    changed = true;
                    continue;
                }

                if (types.Contains(v.a))
                {
                    changed = true;
                    continue;
                }

                rebuilt.push(v);
            }

            if (changed)
            {
                affects.array[i] = rebuilt;
            }
        }
    }

    /// <summary>
    /// 读取本地指定 affect 的剩余秒数 不存在返回 0
    /// </summary>
    public static double GetRemainingSec(
        Entity entity, AffectEntry entry, double baseFps)
    {
        var affects = entity.affects;
        if (affects == null)
        {
            return 0.0;
        }

        var outerIndex = entry.OuterIndex;
        var cannotRemainingSec = outerIndex < 0 || outerIndex >= affects.length;
        if (cannotRemainingSec)
        {
            return 0.0;
        }

        var inner = HashlinkValues.ToObject<ArrayObj>(affects.array[outerIndex]);
        if (inner == null)
        {
            return 0.0;
        }

        var fps = baseFps > 0.0 && double.IsFinite(baseFps) ? baseFps : 60.0;

        FindSlot(inner, entry, out var frames);
        return frames / fps;
    }

    /// <summary>
    /// 清理旧版本用 null 占位留下的空洞
    /// </summary>
    private static ArrayObj CompactNulls(ArrayObj affects, int outerIndex, ArrayObj inner)
    {
        var hasNull = false;
        for (var i = 0; i < inner.length; i++)
        {
            var toVirtualIsMissing = HashlinkValues.ToVirtual<virtual_a_t_uniqId_val_>(inner.array[i]) == null;
            if (toVirtualIsMissing)
            {
                hasNull = true;
                break;
            }
        }

        if (!hasNull)
        {
            return inner;
        }

        var rebuilt = (ArrayObj)ArrayUtils.CreateDyn().array;
        for (var i = 0; i < inner.length; i++)
        {
            var v = HashlinkValues.ToVirtual<virtual_a_t_uniqId_val_>(inner.array[i]);
            var hasV = v != null;
            if (hasV)
            {
                rebuilt.push(v);
            }
        }

        affects.array[outerIndex] = rebuilt;
        return rebuilt;
    }

    private static int FindSlot(ArrayObj inner, AffectEntry e, out double frames)
    {
        for (var i = 0; i < inner.length; i++)
        {
            var v = HashlinkValues.ToVirtual<virtual_a_t_uniqId_val_>(inner.array[i]);
            if (v != null)
            {
                var aMatchesExpectedAAndValMatchesExpectedVal = v.a == e.A
                && v.uniqId == e.UniqId
                && v.val == e.Val;
                if (aMatchesExpectedAAndValMatchesExpectedVal)
                {
                    frames = v.t;
                    return i;
                }
            }
        }

        frames = 0;
        return -1;
    }
}
