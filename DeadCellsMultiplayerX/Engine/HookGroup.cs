namespace DeadCellsMultiplayerX.Engine;

using ModCore.Events;
using ModCore.Modules;

internal sealed class HookGroup : IDisposable
{
    private readonly Stack<Action> releases = [];
    private bool disposed;

    public void Subscribe(Action subscribe, Action unsubscribe)
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);
        subscribe();
        this.Track(unsubscribe);
    }

    public void Listen(IEventReceiver receiver)
        => this.Subscribe(() => EventSystem.AddReceiver(receiver), () => EventSystem.RemoveReceiver(receiver));

    public void Add(IDisposable subscription) => this.Track(subscription.Dispose);

    public void Add(HashlinkHooks.HookHandle hook) => this.Track(hook.Disable);

    private void Track(Action release)
    {
        if (this.disposed)
        {
            release();
            return;
        }
        this.releases.Push(release);
    }

    public void Dispose()
    {
        this.disposed = true;
        List<Exception>? errors = null;
        while (this.releases.TryPop(out var release))
        {
            try
            {
                release();
            }
            catch (Exception ex)
            {
                (errors ??= []).Add(ex);
            }
        }
        if (errors != null)
        {
            throw new AggregateException(errors);
        }
    }
}
