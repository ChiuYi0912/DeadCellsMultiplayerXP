namespace DeadCellsMultiplayerX.Engine.Overrides;

internal sealed class ItemSyncOverrides<THandler> where THandler : Delegate
{
    private readonly Dictionary<string, THandler> handlers = [];

    public bool IsClosed { get; private set; }

    public void Register(string itemId, THandler handler) => this.handlers.TryAdd(itemId, handler);

    public THandler Resolve(string itemId, THandler defaultHandler) => this.handlers.GetValueOrDefault(itemId, defaultHandler);

    public void Close()
    {
        this.IsClosed = true;
        this.handlers.Clear();
    }
}
