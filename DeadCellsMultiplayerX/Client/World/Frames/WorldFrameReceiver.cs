namespace DeadCellsMultiplayerX.Client.World.Frames;

using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Networking.Frames;
using Serilog;

/// <summary>
/// 客户端世界帧接收管理器。
/// 负责 epoch 校验、乱序重排、缺口补发与重同步；
/// 已应用帧的插值历史、静态数据索引与帧统计由独立协作者维护。
/// </summary>
internal sealed class WorldFrameReceiver : IDisposable
{
    /// <summary>
    /// 乱序待处理帧上限。
    /// </summary>
    private const int MAX_PENDING = 64;

    /// <summary>
    /// 单次补发请求的最大帧数。
    /// </summary>
    private const int MAX_NACK_RANGE = 64;

    /// <summary>
    /// 首次补发请求延迟毫秒。
    /// </summary>
    private const long NACK_FIRST_DELAY_MS = 50;

    /// <summary>
    /// 补发请求重试间隔毫秒。
    /// </summary>
    private const long NACK_RETRY_MS = 100;

    /// <summary>
    /// 缺口跳过超时毫秒。
    /// </summary>
    private const long GAP_SKIP_MS = 250;

    /// <summary>
    /// 缺口跳过帧数阈值。
    /// </summary>
    private const int GAP_SKIP_COUNT = 16;

    /// <summary>
    /// 重同步请求重试间隔毫秒。
    /// </summary>
    private const long RESYNC_RETRY_MS = 1000;

    private static readonly ILogger Logger =
        Log.ForContext("SourceContext", "WorldFrameReceiver");

    private readonly GuestGameSession session;
    private readonly int minimumEpochExclusive;
    private Action<WorldFrame>? onFrameDelivered;

    public WorldFrameHistory History { get; } = new();
    public HeroSpawnCache HeroSpawns { get; } = new();
    private readonly FrameDeliveryStats stats = new();

    /// <summary>
    /// 序列/缺口/NACK 状态机；客户端接收策略在构造函数中显式给出。
    /// </summary>
    private readonly FrameSequencer<WorldFrame> sequencer;

    /// <summary>
    /// 上次重同步请求本地时间毫秒。
    /// </summary>
    private long lastResyncRequestLocalMs;

    /// <summary>
    /// 当前重同步请求任务。
    /// </summary>
    private Task<WorldResync>? resyncTask;
    private bool started;
    private bool disposed;
    private int generation;

    /// <summary>
    /// 是否已记录首帧日志。
    /// </summary>
    private bool loggedFirstFrame;

    public WorldFrameReceiver(
        GuestGameSession session,
        Action<WorldFrame> onFrameDelivered,
        int minimumEpochExclusive = -1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumEpochExclusive, -1);
        this.session = session;
        this.minimumEpochExclusive = minimumEpochExclusive;
        this.onFrameDelivered = onFrameDelivered;

        this.sequencer = new FrameSequencer<WorldFrame>(
            new FrameSequencerPolicy
            {
                MaxPending = MAX_PENDING,
                MaxNackRange = MAX_NACK_RANGE,
                NackFirstDelayMs = NACK_FIRST_DELAY_MS,
                NackRetryMs = NACK_RETRY_MS,
                GapSkipMs = GAP_SKIP_MS,
                GapSkipCount = GAP_SKIP_COUNT,
                ResyncOnLargeGap = true,
                ResyncGapMs = 1000,
                ResyncGapFrameCount = MAX_NACK_RANGE,
                OverflowMode = FrameOverflowMode.RequestResync,
                GapSkipMode = FrameGapSkipMode.Earliest,
                SkipOnUnavailable = false,
            },
            frame => frame.Sequence,
            this.DeliverFrame,
            hasBaseline: false,
            requestFrames: this.RequestFramesAsync,
            requestResync: this.RequestResync,
            installResyncBaseline: payload =>
            {
                if (payload is WorldResync resync)
                {
                    this.InstallResyncBaseline(resync);
                }
            },
            log: message => Logger.Warning("{Message}", message));
    }

    /// <summary>
    /// 当前服务端世界 epoch
    /// </summary>
    public int Epoch { get; private set; } = -1;

    /// <summary>
    /// 最近已交付的帧序号
    /// </summary>
    public long LastDeliveredSequence => this.sequencer.LastDelivered;

    /// <summary>
    /// 缺口次数
    /// </summary>
    public int GapCount => this.sequencer.GapCount;

    /// <summary>
    /// 补发请求次数
    /// </summary>
    public int NackSent => this.sequencer.NackSent;

    /// <summary>
    /// 补发响应接收次数
    /// </summary>
    public int BundleReceived => this.sequencer.BundleReceived;

    /// <summary>
    /// 跳过的帧数
    /// </summary>
    public int SkippedFrames => this.sequencer.SkippedFrames;

    /// <summary>
    /// 重同步请求次数
    /// </summary>
    public int ResyncCount { get; private set; }

    /// <summary>
    /// 丢弃的过期帧数
    /// </summary>
    public int DroppedOld => this.sequencer.DroppedOld;

    /// <summary>
    /// 待处理帧溢出次数
    /// </summary>
    public int PendingOverflow => this.sequencer.PendingOverflow;

    /// <summary>
    /// 待处理帧数量
    /// </summary>
    public int PendingCount => this.sequencer.PendingCount;

    /// <summary>
    /// 是否已建立渲染基线
    /// </summary>
    public bool HasBaseline => this.sequencer.HasBaseline;

    /// <summary>
    /// 最近一次应用世界帧的本地时间毫秒
    /// </summary>
    public long LastFrameAppliedAtMs => this.stats.LastFrameAppliedAtMs;

    /// <summary>
    /// 最近一秒实际应用的帧率
    /// </summary>
    public double AppliedFramesPerSecond => this.stats.AppliedFramesPerSecond;

    /// <summary>
    /// 渲染历史中缓存的帧数
    /// </summary>
    public int BufferedFrames => this.History.Count;

    /// <summary>Raised after the baseline delivery handlers return without invalidating this receiver.</summary>
    public event Action<int>? BaselineDelivered;

    public void Start()
    {
        var disposedOrStarted = this.disposed || this.started;
        if (disposedOrStarted)
        {
            return;
        }
        this.started = true;
#if DEBUG
        WorldFrameDebug.Receiver = this;
#endif
        this.sequencer.Start();
    }

    /// <summary>
    /// 服务端广播入口
    /// </summary>
    public void Receive(WorldFrame frame)
    {
        if (!this.started || this.disposed || frame == null)
        {
            return;
        }

        var previousEpoch = this.Epoch;
        if (!this.ObserveEpoch(frame.Epoch))
        {
            return;
        }

        var epochDiffersFromPreviousEpoch = this.Epoch != previousEpoch;
        if (epochDiffersFromPreviousEpoch)
        {
            this.RequestResync(previousEpoch < 0 ? "initial" : "epoch changed");
        }

        var disposedOrFrameEpochDiffersFromEpoch = this.disposed || frame.Epoch != this.Epoch;
        if (disposedOrFrameEpochDiffersFromEpoch)
        {
            return;
        }
        var current = this.generation;

        // 用最新服务端时间校正本地时钟
        this.session.ObserveServerTime((long)frame.ServerTimeMs);

        var disposedOrGenerationDiffersFromCurrent = this.disposed || this.generation != current;
        if (disposedOrGenerationDiffersFromCurrent)
        {
            return;
        }
        // 序列/去重/乱序由共享 sequencer 处理
        this.sequencer.Receive(frame);
    }

    /// <summary>
    /// 处理重同步 补发与缺口
    /// </summary>
    public void Tick(long nowMs)
    {
        var isInactive = !this.started || this.disposed;
        if (isInactive)
        {
            return;
        }
#if DEBUG
        // 调试命令强制重同步
        if (WorldFrameDebug.ConsumeForceResync())
        {
            this.DiscardResyncRequest();
            this.lastResyncRequestLocalMs = 0;
            this.RequestResync("debug");
        }
#endif

        // 轮询异步请求结果 避免阻塞游戏线程
        this.PollResync();

        if (this.disposed)
        {
            return;
        }
        // 序列/缺口/NACK 状态机共享实现
        this.sequencer.Tick(nowMs);
    }

    /// <summary>
    /// 请求全量世界基线
    /// </summary>
    public void RequestResync(string reason)
    {
        var becameInactive = !this.started || this.disposed;
        if (becameInactive)
        {
            return;
        }
        // 已有请求在途 不重复发送
        var hasResyncTaskAndNotResyncTaskIsCompleted = this.resyncTask != null && !this.resyncTask.IsCompleted;
        if (hasResyncTaskAndNotResyncTaskIsCompleted)
        {
            return;
        }

        // 限制重同步频率
        var now = Environment.TickCount64;
        var nowDifferenceBelowResyncRetryMs = now - this.lastResyncRequestLocalMs < RESYNC_RETRY_MS;
        if (nowDifferenceBelowResyncRetryMs)
        {
            return;
        }

        this.lastResyncRequestLocalMs = now;
        this.ResyncCount++;
        this.DiscardResyncRequest();

        // 正常同步原因记 Information 缺口或溢出记 Warning
        var reasonMatchesRange = reason is "initial" or "epoch changed" or "baseline retry" or "debug";
        if (reasonMatchesRange)
        {
            Logger.Information(
                "Request world resync: epoch={Epoch} reason={Reason}", this.Epoch, reason);
        }
        else
        {
            Logger.Warning(
                "Request world resync: epoch={Epoch} reason={Reason}", this.Epoch, reason);
        }

        try
        {
            var current = this.generation;
            var request = this.session.Server.RequestWorldResync(this.Epoch);
            var disposedOrCurrentDiffersFromGeneration = this.disposed || current != this.generation;
            if (disposedOrCurrentDiffersFromGeneration)
            {
                _ = ObserveDiscardedResyncAsync(request);
            }
            else
            {
                this.resyncTask = request;
            }
        }
        catch (Exception ex)
        {
            // 失败时清空任务 下一 tick 重试
            Logger.Warning(ex, "RequestWorldResync failed");
            this.resyncTask = null;
        }
    }

    /// <summary>
    /// 重置管理器状态
    /// </summary>
    public void Reset()
    {
        if (this.disposed)
        {
            return;
        }
        this.ResetCore();
    }

    private void ResetCore()
    {
        this.generation++;
        this.DiscardResyncRequest();
        this.History.Clear();
        this.HeroSpawns.Clear();
        this.Epoch = -1;
        this.sequencer.Reset();
        this.lastResyncRequestLocalMs = 0;
        this.loggedFirstFrame = false;
        this.stats.Reset();
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }
        this.disposed = true;
        this.ResetCore();
        this.onFrameDelivered = null;
        BaselineDelivered = null;

#if DEBUG
        var receiverMatchesInstance = WorldFrameDebug.Receiver == this;
        if (receiverMatchesInstance)
        {
            WorldFrameDebug.Receiver = null;
        }
#endif
    }

    /// <summary>
    /// 应用全量世界基线
    /// </summary>
    public void InstallResyncBaseline(WorldResync resync)
    {
        if (!this.started || this.disposed || resync == null)
        {
            return;
        }

        // 迟到的重同步响应不应把已前进的时间线回退
        var hasBaselineAndSequenceBelowLastDelivered = this.sequencer.HasBaseline && resync.Epoch == this.Epoch
            && resync.Sequence < this.sequencer.LastDelivered;
        if (hasBaselineAndSequenceBelowLastDelivered)
        {
            this.sequencer.NoteDroppedOld();
            return;
        }

        if (!this.ObserveEpoch(resync.Epoch))
        {
            return;
        }

        var current = this.generation;

        this.session.ObserveServerTime((long)resync.ServerTimeMs);

        var disposedOrCurrentDiffersFromGenerationNow = this.disposed || current != this.generation;
        if (disposedOrCurrentDiffersFromGenerationNow)
        {
            return;
        }
        // 基线覆盖当前状态 清空旧时间线与缓存
        this.History.Clear();
        this.HeroSpawns.Clear();
        this.sequencer.AdoptBaseline(resync.Sequence);

        // 将基线包装成世界帧，沿用帧交付流程
        var baseline = new WorldFrame
        {
            Epoch = resync.Epoch,
            Sequence = resync.Sequence,
            ServerTimeMs = resync.ServerTimeMs,
            Heroes = resync.Heroes ?? [],
            Spawned = resync.Spawns ?? [],
            Despawned = [],
            Entities = resync.Entities ?? [],
            SpawnedEntities = resync.EntitySpawns ?? [],
            DespawnedEntities = [],
            EntityEvents = [],
            AreaAffects = resync.AreaAffects ?? [],
            LootAwards = resync.LootAwards ?? [],
            ItemDropAwards = resync.ItemDropAwards ?? [],
            BrokenGoldNuggets = resync.BrokenGoldNuggets ?? [],
            ProcessedMobDamageCommands = resync.ProcessedMobDamageCommands ?? [],
        };

        this.sequencer.DeliverDirectly(baseline);

        var isResyncStale = this.disposed || current != this.generation || this.Epoch != resync.Epoch
            || !this.session.CanAcceptWorldFramesForEpoch(resync.Epoch);
        if (isResyncStale)
        {
            return;
        }
        Logger.Information(
            "World resync applied: epoch={Epoch} seq={Sequence} heroes={Heroes}",
            resync.Epoch, resync.Sequence, baseline.Heroes.Count);
        this.BaselineDelivered?.Invoke(resync.Epoch);
    }

    /// <summary>
    /// 普通帧与重同步共用 epoch 边界；旧 epoch 不得触发会话状态更新。
    /// </summary>
    private bool ObserveEpoch(int epoch)
    {
        var isEpochUnavailable = epoch < 0 || epoch <= this.minimumEpochExclusive || epoch < this.Epoch
            || !this.session.CanAcceptWorldFramesForEpoch(epoch);
        if (isEpochUnavailable)
        {
            this.sequencer.NoteDroppedOld();
            return false;
        }

        var epochExceedsEpoch = epoch > this.Epoch;
        if (epochExceedsEpoch)
        {
            // 首次确定 epoch 时保留 Start 已发出的基线请求。
            var epochIsNonnegative = this.Epoch >= 0;
            if (epochIsNonnegative)
            {
                this.Reset();
            }

            this.Epoch = epoch;
            var current = this.generation;
            this.session.ObserveWorldEpoch(epoch);
            return !this.disposed && this.generation == current && this.Epoch == epoch;
        }

        return true;
    }

    private async Task<FrameSequencerBatch<WorldFrame>> RequestFramesAsync(
        long from,
        long to)
    {
        if (this.disposed)
        {
            return FrameSequencerBatch<WorldFrame>.Empty;
        }
        var requestGeneration = this.generation;
        var bundle = await this.session.Server.RequestWorldFrames(
            new WorldFrameRangeRequest
            {
                FromSequence = from,
                ToSequence = to,
            });

        if (this.disposed || requestGeneration != this.generation || bundle == null)
        {
            return FrameSequencerBatch<WorldFrame>.Empty;
        }

        // NACK frames still go through the epoch gate that OnFrame applies.
        var frames = (bundle.Frames ?? [])
            .Where(frame => frame != null && frame.Epoch == this.Epoch)
            .ToList();

        return new FrameSequencerBatch<WorldFrame>(
            frames,
            Unavailable: false,
            Resync: bundle.Resync);
    }

    private void PollResync()
    {
        if (this.resyncTask == null || !this.resyncTask.IsCompleted)
        {
            return;
        }

        var task = this.resyncTask;
        this.resyncTask = null;
        if (task.IsCompletedSuccessfully)
        {
            this.InstallResyncBaseline(task.Result);
        }
        else if (task.IsFaulted)
        {
            Logger.Warning(task.Exception, "RequestWorldResync faulted");
        }
    }

    private void DiscardResyncRequest()
    {
        var task = this.resyncTask;
        this.resyncTask = null;
        if (task != null)
        {
            _ = ObserveDiscardedResyncAsync(task);
        }
    }

    private static async Task ObserveDiscardedResyncAsync(Task<WorldResync> task)
    {
        // RPC belongs to the session. Reset/Dispose detach the result without
        // blocking the game thread or abandoning a possible background failure.
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Discarded world resync request failed");
        }
    }

    /// <summary>
    /// 应用连续帧
    /// </summary>
    private void DeliverFrame(WorldFrame frame)
    {
        if (this.disposed || frame == null)
        {
            return;
        }

        var cannotApplyFrameForEpoch = frame.Epoch != this.Epoch
            || !this.session.CanAcceptWorldFramesForEpoch(frame.Epoch);
        if (cannotApplyFrameForEpoch)
        {
            return;
        }

        var current = this.generation;

        this.History.Add(frame, frame.ServerTimeMs / 1000.0);
        this.HeroSpawns.AddRange(frame.Spawned);

        // 首帧日志用于确认世界帧链路正常
        if (!this.loggedFirstFrame)
        {
            this.loggedFirstFrame = true;
            Logger.Information(
                "First world frame applied: epoch={Epoch} seq={Sequence} heroes={Heroes}",
                frame.Epoch, frame.Sequence, frame.Heroes?.Count ?? 0);
        }

        // 校验静态数据后通知实体做存在性对账
        this.ValidateSpawns(frame);
        var isFrameNoLongerCurrent = this.disposed || this.generation != current || !this.session.CanAcceptWorldFramesForEpoch(frame.Epoch);
        if (isFrameNoLongerCurrent)
        {
            return;
        }
        this.onFrameDelivered?.Invoke(frame);

        var isDeliveryStillCurrent = !this.disposed && this.generation == current;
        if (isDeliveryStillCurrent)
        {
            this.stats.NoteApplied(Environment.TickCount64);
        }
    }

    /// <summary>
    /// 校验英雄静态数据是否存在。
    /// 版本差异只记录，不触发全量 resync：服务端静态数据变化会通过普通
    /// Spawned 帧送达，若该帧丢失，客户端下一次周期性的 spawn 刷新会修复；
    /// 若每次版本差异都 resync，会把 20Hz 时间线反复清空，造成明显卡顿。
    /// </summary>
    private void ValidateSpawns(WorldFrame frame)
    {
        if (frame.Heroes == null)
        {
            return;
        }

        foreach (var hero in frame.Heroes)
        {
            if (hero == null)
            {
                continue;
            }

            if (!this.HeroSpawns.TryGet(hero.GUID, out var spawn))
            {
                this.RequestResync("spawn missing");
                return;
            }

            var versionDiffersFromSpawnVersion = spawn.Version != hero.SpawnVersion;
            if (versionDiffersFromSpawnVersion)
            {
                Logger.Debug(
                    "Spawn version pending: guid={Guid} local={Local} remote={Remote}",
                    hero.GUID, spawn.Version, hero.SpawnVersion);
            }
        }
    }
}
