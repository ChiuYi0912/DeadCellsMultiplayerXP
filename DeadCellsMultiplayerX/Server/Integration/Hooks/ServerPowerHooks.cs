namespace DeadCellsMultiplayerX.Server.Integration.Hooks;

using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using dc;

internal sealed class ServerPowerHooks
{
    internal void RegisterHooks(HookGroup group) => group.Subscribe(
            () => Hook_Power.update += this.Hook_Power_update,
            () => Hook_Power.update -= this.Hook_Power_update);

    //暂时修复
    private void Hook_Power_update(Hook_Power.orig_update orig, Power self)
    {
        if (self == null)
        {
            return;
        }

        var owner = self.owner;
        if (owner == null || owner._level == null)
        {
            self.destroy();
            return;
        }

        orig(self);
    }
}
