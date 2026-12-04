namespace DeadCellsMultiplayerX.Server.World.Heroes.Actions;

using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Networking.HeroMessages;

/// <summary>
/// 服务端动作的 epoch、事件编号与待广播结果；不持有 Hero。
/// </summary>
internal sealed class ServerActorState
{
    private readonly List<HeroEventMessage> pendingEvents = [];

    private long nextEventId;

    /// <summary>
    /// 当前动作 epoch；未开始时为 -1
    /// </summary>
    public int Epoch { get; private set; } = -1;

    /// <summary>
    /// 取得本 epoch 内唯一的动作结果 id。
    /// </summary>
    public long NextEventId() => ++this.nextEventId;

    public HeroEventMessage CreateEvent<TData>(string guid, long commandId, long timeMs,
        string levelId, int subLevelIndex, int heroGeneration, TData data) where TData : class
    {
        var (typeId, payload) = HeroMessageProtocol.Codec.Encode(data, HeroMessageDirection.ServerToClient);
        return new HeroEventMessage
        {
            Epoch = this.Epoch,
            EventId = this.NextEventId(),
            CommandId = commandId,
            CasterGuid = guid,
            ServerTimeMs = timeMs,
            LevelId = levelId,
            SubLevelIndex = subLevelIndex,
            HeroGeneration = heroGeneration,
            TypeId = typeId,
            Payload = payload,
        };
    }

    /// <summary>
    /// 开始新 epoch
    /// </summary>
    public void BeginEpoch(int epoch)
    {
        this.Epoch = epoch;
        this.Reset();
    }

    /// <summary>
    /// 清空当前 epoch 的待广播事件。
    /// </summary>
    public void Reset()
    {
        this.pendingEvents.Clear();
        this.nextEventId = 0;
    }

    /// <summary>
    /// 记录一次动作结果
    /// </summary>
    public void RecordEvent(HeroEventMessage outcome)
        => this.pendingEvents.Add(outcome);

    /// <summary>
    /// 读取待广播的动作结果
    /// </summary>
    public List<HeroEventMessage> PeekEvents() => [.. this.pendingEvents];

    public void CommitEvents(int count) => this.pendingEvents.RemoveRange(0, count);
}
