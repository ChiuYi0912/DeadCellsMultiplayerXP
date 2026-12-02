namespace DeadCellsMultiplayerX.Foundation.Lifecycle;

using ModCore.Events;

/// <summary>Owns a ModCore event subscription for a component with synchronous cleanup.</summary>
internal abstract class ScopedEventReceiver : IEventReceiver, IDisposable
{
    protected ScopedEventReceiver() => EventSystem.AddReceiver(this);

    public bool IsDisposed { get; private set; }

    public void Dispose()
    {
        if (this.IsDisposed)
        {
            return;
        }

        this.IsDisposed = true;
        EventSystem.RemoveReceiver(this);
        this.OnDispose();
    }

    protected virtual void OnDispose() { }
}
