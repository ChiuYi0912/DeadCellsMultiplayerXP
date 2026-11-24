namespace DeadCellsMultiplayerX.Server.World.Heroes.Actions;

using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Networking.HeroMessages;

/// <summary>保留原始事件顺序，在 block/counter 调用栈结束后冻结格挡数据。</summary>
internal sealed class HeroEventJournal
{
    private readonly List<Entry> pending = [];

    public void Record(HeroEventMessage message) => this.pending.Add(new Entry(message, null));
    public void RecordBlock(HeroEventMessage message, ShieldBlockData data) => this.pending.Add(new Entry(message, data));

    public List<HeroEventMessage> Peek()
    {
        var result = new List<HeroEventMessage>(this.pending.Count);
        foreach (var entry in this.pending)
        {
            if (entry.Block is { } block)
            {
                var (typeId, payload) = HeroMessageProtocol.Codec.Encode(block, HeroMessageDirection.ServerToClient);
                entry.Message.TypeId = typeId;
                entry.Message.Payload = payload;
                entry.Block = null;
            }
            result.Add(entry.Message);
        }
        return result;
    }

    public void Commit(int count) => this.pending.RemoveRange(0, count);
    public void Clear() => this.pending.Clear();

    private sealed class Entry(HeroEventMessage message, ShieldBlockData? block)
    {
        public HeroEventMessage Message { get; } = message;
        public ShieldBlockData? Block { get; set; } = block;
    }
}
