namespace DeadCellsMultiplayerX.Server.Integration.Hooks;

using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using dc;
using dc.libs.heaps.slib;

internal sealed class ServerEntityHooks
{
    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_Entity.setColorMap += this.Hook_Entity_setColorMap,
            () => Hook_Entity.setColorMap -= this.Hook_Entity_setColorMap);
        group.Subscribe(
            () => Hook_Entity._isOnScreen += this.Hook_Entity__isOnScreen,
            () => Hook_Entity._isOnScreen -= this.Hook_Entity__isOnScreen);
    }

    private void Hook_Entity_setColorMap(Hook_Entity.orig_setColorMap orig, Entity self, String model, String skin, HSprite sspr)
        => orig(self, model, skin, sspr);

    private bool Hook_Entity__isOnScreen(Hook_Entity.orig__isOnScreen orig, Entity self)
        => true;
}
