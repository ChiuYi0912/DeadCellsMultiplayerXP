namespace DeadCellsMultiplayerX.Engine.Adapters.Entities;

using dc;
using dc.pr;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;

internal sealed class NativeDropCapture<TDrop>(Predicate<TDrop>? accepts = null) where TDrop : Entity
{
    private readonly List<TDrop> registered = [];
    private Level? activeLevel;

    public void RegisterHooks(HookGroup hooks)
        => hooks.Subscribe(
            () => Hook_Level.registerEntity += this.Hook_Level_registerEntity,
            () => Hook_Level.registerEntity -= this.Hook_Level_registerEntity
        );

    public void Run(Level? level, Action generate, Action<TDrop> onCreated)
    {
        using var scope = this.Begin(level, onCreated);
        generate();
        scope.NotifyCreated();
    }

    internal bool IsCapturing(Level level) => ReferenceEquals(this.activeLevel, level);

    internal Scope Begin(Level? level, Action<TDrop> onCreated)
    {
        var scope = new Scope(this, this.activeLevel, this.registered.Count, onCreated);
        this.activeLevel = level;
        return scope;
    }

    private void Hook_Level_registerEntity(Hook_Level.orig_registerEntity orig, Level self, Entity entity)
    {
        orig(self, entity);
        if (ReferenceEquals(self, this.activeLevel) && entity is TDrop drop && (accepts == null || accepts(drop)))
        {
            this.registered.Add(drop);
        }
    }

    internal readonly struct Scope(NativeDropCapture<TDrop> owner, Level? previousLevel, int first, Action<TDrop> onCreated) : IDisposable
    {
        public void NotifyCreated()
        {
            var count = owner.registered.Count;
            for (var i = first; i < count; i++)
            {
                var entity = owner.registered[i];
                if (!entity.destroyed && entity.initDone)
                {
                    onCreated(entity);
                }
            }
        }

        public void Dispose()
        {
            owner.activeLevel = previousLevel;
            owner.registered.RemoveRange(first, owner.registered.Count - first);
        }
    }
}
