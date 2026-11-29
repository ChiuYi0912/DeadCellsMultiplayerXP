namespace DeadCellsMultiplayerX.Engine.Hooks.Shared;

/// <summary>
/// 一组 Hook 租约；按相反顺序释放。
/// </summary>
internal sealed class HookGroup : IDisposable
{
    private readonly List<IDisposable> leases = [];
    private bool disposed;

    /// <summary>安装订阅并记录对应的退订操作。</summary>
    public void Subscribe(Action subscribe, Action unsubscribe)
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);
        subscribe();
        this.Add(new HookLease(unsubscribe));
    }

    public void Add(IDisposable lease)
    {
        if (lease == null)
        {
            return;
        }

        if (this.disposed)
        {
            lease.Dispose();
            return;
        }

        this.leases.Add(lease);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        for (var i = this.leases.Count - 1; i >= 0; i--)
        {
            this.leases[i].Dispose();
        }

        this.leases.Clear();
    }
}
