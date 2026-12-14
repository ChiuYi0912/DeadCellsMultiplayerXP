namespace DeadCellsMultiplayerX.Server.World.Heroes.Actions;

using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Networking.HeroMessages;

internal sealed class ServerActorState
{
    private readonly List<HeroEventMessage> pendingEvents = [];
    private long nextEventId;
    public int Epoch { get; private set; } = -1;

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

    public void BeginEpoch(int epoch)
    {
        this.Epoch = epoch;
        this.Reset();
    }

    public void Reset()
    {
        this.pendingEvents.Clear();
        this.nextEventId = 0;
    }

    public void RecordEvent(HeroEventMessage outcome)
        => this.pendingEvents.Add(outcome);

    public List<HeroEventMessage> PeekEvents() => [.. this.pendingEvents];

    internal void RecordVisualEffect(string guid, HeroVisualEffectSample sample, HeroDynamic state)
    {
        var pendingEventsCountBelow256 = this.pendingEvents.Count < 256;
        if (pendingEventsCountBelow256)
        {
            this.RecordEvent(this.CreateEvent(guid, 0, sample.TimeMs, state.LevelId,
                state.SubLevelIndex, state.HeroGeneration, sample.Effect));
        }
    }

    public void CommitEvents(int count) => this.pendingEvents.RemoveRange(0, count);
}
