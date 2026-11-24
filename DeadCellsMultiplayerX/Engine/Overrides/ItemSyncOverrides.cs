namespace DeadCellsMultiplayerX.Engine.Overrides;

/// <summary>单个 Hero 管理器的特殊执行入口；没有注册时使用默认实现。</summary>
internal sealed class ItemSyncOverrides<THandler> where THandler : Delegate
{
    private readonly Dictionary<string, THandler> handlers = [];

    public bool IsClosed { get; private set; }

    public void Register(string itemId, THandler handler)
    {
        ObjectDisposedException.ThrowIf(this.IsClosed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        ArgumentNullException.ThrowIfNull(handler);
        if (!this.handlers.TryAdd(itemId, handler))
        {
            throw new ArgumentException($"An execution override is already registered for '{itemId}'.", nameof(itemId));
        }
    }

    public THandler Resolve(string itemId, THandler defaultHandler)
    {
        ObjectDisposedException.ThrowIf(this.IsClosed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        ArgumentNullException.ThrowIfNull(defaultHandler);
        return this.handlers.GetValueOrDefault(itemId, defaultHandler);
    }

    public void Close()
    {
        this.IsClosed = true;
        this.handlers.Clear();
    }
}
