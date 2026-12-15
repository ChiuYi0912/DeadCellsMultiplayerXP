namespace DeadCellsMultiplayerX.Server.Session.World.Mobs;

using DeadCellsMultiplayerX.Contracts.MobBehavior;

internal sealed class ServerMobEventOutbox
{
    private readonly List<MobModifierEvent> pending = [];

    /// <inheritdoc />
    public void Enqueue(MobModifierEvent evt)
    {
        if (evt == null)
        {
            return;
        }

        this.pending.Add(evt);
    }

    /// <inheritdoc />
    public IReadOnlyList<MobModifierEvent> Peek() => [.. this.pending];

    /// <inheritdoc />
    public void Commit(int count) => this.pending.RemoveRange(0, count);

    /// <inheritdoc />
    public void Clear() => this.pending.Clear();
}
