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
        var previous = this.activeLevel;
        var first = this.registered.Count;
        this.activeLevel = level;
        try
        {
            generate();
            var count = this.registered.Count;
            for (var i = first; i < count; i++)
            {
                var entity = this.registered[i];
                if (!entity.destroyed && entity.initDone)
                {
                    onCreated(entity);
                }
            }
        }
        finally
        {
            this.activeLevel = previous;
            this.registered.RemoveRange(first, this.registered.Count - first);
        }
    }

    private void Hook_Level_registerEntity(Hook_Level.orig_registerEntity orig, Level self, Entity entity)
    {
        orig(self, entity);
        if (ReferenceEquals(self, this.activeLevel) && entity is TDrop drop && (accepts == null || accepts(drop)))
        {
            this.registered.Add(drop);
        }
    }
}
