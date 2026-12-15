namespace DeadCellsMultiplayerX.Gameplay.Loot;

using dc;
using dc.pr;
using DeadCellsMultiplayerX.Engine;

internal sealed class DropCapture<TDrop> : IDisposable where TDrop : Entity
{
    private readonly List<TDrop> registered = [];
    private Level? activeLevel;

    private readonly Predicate<TDrop>? accepts;

    public DropCapture(Predicate<TDrop>? accepts = null)
    {
        this.accepts = accepts;
        Hook_Level.registerEntity += this.Hook_Level_registerEntity;
    }

    public void Dispose() => Hook_Level.registerEntity -= this.Hook_Level_registerEntity;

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
        if (ReferenceEquals(self, this.activeLevel) && entity is TDrop drop)
        {
            var acceptsIsMissingOrAccepts = this.accepts == null || this.accepts(drop);
            if (acceptsIsMissingOrAccepts)
            {
                this.registered.Add(drop);
            }
        }
    }

    internal readonly struct Scope(DropCapture<TDrop> owner, Level? previousLevel, int first, Action<TDrop> onCreated) : IDisposable
    {
        public void NotifyCreated()
        {
            var count = owner.registered.Count;
            for (var i = first; i < count; i++)
            {
                var entity = owner.registered[i];
                var isDropInitialized = !entity.destroyed && entity.initDone;
                if (isDropInitialized)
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
