namespace DeadCellsMultiplayerX.Client.Guest.Session.Upload;

using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;

/// <summary>
/// 客户端发送缓冲
/// 保存最新采集结果，组装上传帧并保留服务端 NACK 补发历史
/// </summary>
internal sealed class ClientFrameSendBuffer
{
    private const int MAX_HISTORY = 256;
    private const int SPAWN_REFRESH_FRAMES = 60;

    private long firstSequence;
    private long frameId;

    private HeroSpawn? lastSpawn;
    private HeroSpawn? capturedSpawn;
    private HeroDynamic? capturedDynamic;

    private List<HeroCombatVisualSample>? capturedCombatVisuals;
    private readonly List<ClientWorldFrame> history = [];
    private readonly List<(LevelKey Level, int Generation, HeroVisualEffectSample Sample)> visualEffects = [];

    private int framesSinceSpawn;
    private long capturedTimeMs;

    public int Epoch { get; private set; }

    private long lastSequence = -1;

    public void RecordVisualEffect(LevelKey level, int generation, HeroVisualEffectSample sample)
    {
        var isContinuous = sample.Effect.Particle?.IsContinuous == true;
        var isContinuousEffectLimitReached = isContinuous && this.visualEffects.Count(entry => entry.Sample.Effect.Particle?.IsContinuous == true)
            >= HeroParticleEffect.MaxContinuousPerUpload;
        if (isContinuousEffectLimitReached)
        {
            return;
        }

        var isEffectBufferFull = this.visualEffects.Count == HeroVisualEffectData.MaxEffectsPerUpload;
        if (isEffectBufferFull)
        {
            if (isContinuous)
            {
                return;
            }

            var continuousIndex = this.visualEffects.FindIndex(entry => entry.Sample.Effect.Particle?.IsContinuous == true);
            this.visualEffects.RemoveAt(continuousIndex >= 0 ? continuousIndex : 0);
        }
        this.visualEffects.Add((level, generation, sample));
    }

    /// <summary>
    /// 保存上传器采集的最新状态；上传请求在途时允许覆盖尚未组帧的结果。
    /// </summary>
    public void StoreCapture(HeroSpawn spawn, HeroDynamic state, long syncedTimeMs,
        List<HeroCombatVisualSample>? combatVisuals = null)
    {
        this.capturedSpawn = spawn;
        this.capturedDynamic = state;
        this.capturedCombatVisuals = combatVisuals;
        this.capturedTimeMs = syncedTimeMs;
    }

    /// <summary>
    /// 用最近一次采集构建世界帧,分配序号并写入发送历史
    /// </summary>
    public ClientWorldFrame? BuildFrameAndRecord(long appliedLootAward, long appliedItemDropAward, bool forceSpawn)
    {
        if (this.capturedDynamic == null)
        {
            return null;
        }

        var sequence = this.lastSequence + 1;
        var frame = ++this.frameId;

        var upload = new HeroUpload
        {
            ClientTime = this.capturedTimeMs,
            FrameId = (uint)frame,
            Dynamic = this.capturedDynamic,
            VisualEffects = this.CollectVisualEffects(this.capturedDynamic),
            CombatVisuals = this.capturedCombatVisuals,
        };

        // 静态数据在首次、变化时附带,并定期重发作为关键帧
        this.framesSinceSpawn++;
        var shouldIncludeSpawn = this.capturedSpawn != null
            && (forceSpawn || this.lastSpawn == null
                || !this.capturedSpawn.SameAs(this.lastSpawn)
                || this.framesSinceSpawn >= SPAWN_REFRESH_FRAMES);
        if (shouldIncludeSpawn)
        {
            upload.Spawn = this.capturedSpawn;
            this.lastSpawn = this.capturedSpawn;
            this.framesSinceSpawn = 0;
        }

        var result = new ClientWorldFrame
        {
            Epoch = this.Epoch,
            Sequence = sequence,
            ClientTimeMs = this.capturedTimeMs,
            FrameId = frame,
            Heroes = [upload],
            AppliedLootAward = appliedLootAward,
            AppliedItemDropAward = appliedItemDropAward,
        };

        this.history.Add(result);
        var isFirstHistoryFrame = this.history.Count == 1;
        if (isFirstHistoryFrame)
        {
            this.firstSequence = sequence;
        }

        this.lastSequence = sequence;

        var isHistoryOverCapacity = this.history.Count > MAX_HISTORY;
        if (isHistoryOverCapacity)
        {
            this.history.RemoveRange(0, this.history.Count - MAX_HISTORY);
            this.firstSequence = this.history[0].Sequence;
        }

        this.ClearCapture();
        return result;
    }

    /// <summary>
    /// 按序号返回可补发的帧;历史已淘汰时标记 Unavailable
    /// </summary>
    /// <param name="request">帧数据</param>
    /// <returns><see cref="ClientFrameBundle"/></returns>
    public ClientFrameBundle BuildBundle(ClientFrameRangeRequest request)
    {
        var bundle = new ClientFrameBundle();
        if (request == null || request.ToSequence < request.FromSequence)
        {
            bundle.Unavailable = true;
            return bundle;
        }

        var isRangeOutsideHistory = this.history.Count == 0
            || request.FromSequence < this.firstSequence
            || request.ToSequence > this.lastSequence;
        if (isRangeOutsideHistory)
        {
            bundle.Unavailable = true;
        }

        var start = Math.Max(request.FromSequence, this.firstSequence);
        var end = Math.Min(request.ToSequence, this.lastSequence);
        for (var seq = start; seq <= end; seq++)
        {
            var index = (int)(seq - this.firstSequence);
            var isHistoryIndexValid = index >= 0 && index < this.history.Count;
            if (isHistoryIndexValid)
            {
                bundle.Frames.Add(this.history[index]);
            }
        }

        return bundle;
    }

    /// <summary>
    /// 观测到更大的服务端 epoch:清空历史并重置序号
    /// </summary>
    /// <param name="epoch"></param>
    public void SetEpoch(int epoch)
    {
        var isOldOrDuplicateEpoch = epoch <= this.Epoch;
        if (isOldOrDuplicateEpoch)
        {
            return;
        }

        this.Epoch = epoch;
        this.history.Clear();
        this.firstSequence = 0;
        this.lastSequence = -1;
        this.frameId = 0;
        this.lastSpawn = null;
        this.framesSinceSpawn = 0;
        this.ClearCapture();
    }

    /// <summary>
    /// 本地英雄重新初始化
    /// </summary>
    /// <remarks>用于下一帧强制携带静态数据</remarks>
    public void ResetLocalHeroState()
    {
        this.lastSpawn = null;
        this.framesSinceSpawn = 0;
        this.ClearCapture();
    }

    public void Clear()
    {
        this.history.Clear();
        this.firstSequence = 0;
        this.lastSequence = -1;
        this.frameId = 0;
        this.lastSpawn = null;
        this.framesSinceSpawn = 0;
        this.ClearCapture();
    }

    private List<HeroVisualEffectSample>? CollectVisualEffects(HeroDynamic state)
    {
        List<HeroVisualEffectSample>? effects = null;
        var level = LevelKey.Make(state.LevelId, state.SubLevelIndex);
        foreach (var (key, generation, sample) in this.visualEffects)
        {
            var isEffectCurrent = key == level && generation == state.HeroGeneration
                && sample.TimeMs >= this.capturedTimeMs - HeroVisualEffectData.MaxAgeMs;
            if (isEffectCurrent)
            {
                (effects ??= []).Add(sample);
            }
        }
        return effects;
    }

    private void ClearCapture()
    {
        this.visualEffects.Clear();
        this.capturedSpawn = null;
        this.capturedDynamic = null;
        this.capturedCombatVisuals = null;
        this.capturedTimeMs = 0;
    }
}
