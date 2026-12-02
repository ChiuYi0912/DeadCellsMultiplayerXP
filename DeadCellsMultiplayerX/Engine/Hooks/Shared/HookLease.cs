namespace DeadCellsMultiplayerX.Engine.Hooks.Shared;

internal sealed class HookLease(Action? unsubscribe) : IDisposable
{
    private Action? unsubscribe = unsubscribe;

    public bool IsDisposed { get; private set; }

    public void Dispose()
    {
        if (this.IsDisposed)
        {
            return;
        }

        this.IsDisposed = true;
        var action = this.unsubscribe;
        this.unsubscribe = null;
        action?.Invoke();
    }
}
