namespace DeadCellsMultiplayerX.Server.Integration.Hooks;

using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using dc;
using dc.libs.heaps.slib;

/// <summary>
/// 进程级实体 Hook：颜色适配与关闭服务端视口裁剪。
/// </summary>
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

    private void Hook_Entity_setColorMap(
        Hook_Entity.orig_setColorMap orig,
        Entity self,
        String model,
        String skin,
        HSprite sspr) => orig(self, model, skin, sspr);

    /// <summary>
    /// 服务端不做视口裁剪。
    /// </summary>
    private bool Hook_Entity__isOnScreen(Hook_Entity.orig__isOnScreen orig, Entity self) => true;
}
