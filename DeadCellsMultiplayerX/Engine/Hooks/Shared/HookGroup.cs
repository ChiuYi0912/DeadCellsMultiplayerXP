namespace DeadCellsMultiplayerX.Engine.Hooks.Shared;

internal sealed class HookGroup : IDisposable
{
    private readonly List<IDisposable> leases = [];
    private bool disposed;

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
