namespace DeadCellsMultiplayerX.Engine.Adapters.Loot;

using dc;
using dc.en.inter;
using dc.en.loot;
using dc.pr;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;

/// <summary>Observes loot registered synchronously by one native generator.</summary>
internal sealed class NativeLootCapture
{
    private readonly List<Entity> registered = [];
    private Level? activeLevel;

    public void RegisterHooks(HookGroup hooks)
        => hooks.Subscribe(() => Hook_Level.registerEntity += this.Hook_Level_registerEntity,
            () => Hook_Level.registerEntity -= this.Hook_Level_registerEntity);

    public bool Run(Level? level, Action generate, Action<Entity> onCreated)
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
            return count > first;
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
        if (ReferenceEquals(self, this.activeLevel) && entity is GoldOre or Gem or GenericCell or ItemDrop)
        {
            this.registered.Add(entity);
        }
    }
}
