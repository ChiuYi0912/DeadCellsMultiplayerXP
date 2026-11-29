namespace DeadCellsMultiplayerX.Server.Integration.Hooks;

using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Server;

/// <summary>
/// 服务端进程级 Hook 组合根；世界 Actor 的 Hook 由各组件自行持有。
/// </summary>
internal static class ServerHookBootstrap
{
    public static void Install(ServerRuntime server, HookGroup group)
    {
        new ServerLifecycleHooks(server).RegisterHooks(group);
        new ServerEntityHooks().RegisterHooks(group);
        new ServerCombatHooks().RegisterHooks(group);
        new ServerPowerHooks().RegisterHooks(group);
        new ServerLevelHooks(server).RegisterHooks(group);
    }

}
