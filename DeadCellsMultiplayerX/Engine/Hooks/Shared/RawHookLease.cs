namespace DeadCellsMultiplayerX.Engine.Hooks.Shared;

using ModCore.Modules;

internal sealed class RawHookLease(HashlinkHooks.HookHandle handle) : IDisposable
{
    private HashlinkHooks.HookHandle? handle = handle;

    public bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (this.IsDisposed)
        {
            return;
        }

        this.IsDisposed = true;
        var current = this.handle;
        this.handle = null;
        current?.Disable();
    }
}
