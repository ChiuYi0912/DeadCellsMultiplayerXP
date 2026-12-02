namespace DeadCellsMultiplayerX.Server.Integration.Hooks;

using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Death;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Server;

internal static class ServerHookBootstrap
{
    public static void Install(ServerRuntime server, HookGroup group)
    {
        MobDeathHooks.Register(group);
        new ServerLifecycleHooks(server).RegisterHooks(group);
        new ServerEntityHooks().RegisterHooks(group);
        new ServerCombatHooks().RegisterHooks(group);
        new ServerPowerHooks().RegisterHooks(group);
        new ServerLevelHooks(server).RegisterHooks(group);
    }

}
