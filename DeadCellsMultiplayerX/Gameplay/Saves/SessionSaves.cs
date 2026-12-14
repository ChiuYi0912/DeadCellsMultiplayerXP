namespace DeadCellsMultiplayerX.Gameplay.Saves;

using DeadCellsMultiplayerX.Engine;
using Hashlink.Proxy.Clousre;
using ModCore;
using ModCore.Modules;

internal static class SessionSaves
{
    internal static void DisableCloudSync(HookGroup hooks)
    {
        var platformMatchesSteam = GameInfo.Platform == GameInfo.PlatformKind.Steam;
        if (platformMatchesSteam)
        {
            hooks.Add(HashlinkHooks.Instance.CreateHook("tool.$File", "getSteamCloudStatus", ReadCloudStatus));
            hooks.Add(HashlinkHooks.Instance.CreateHook("tool.$File", "saveSteamCloudStatus", SaveCloudStatus));
        }
    }

    private static bool? ReadCloudStatus(HashlinkClosure _) => null;

    private static void SaveCloudStatus(HashlinkClosure _) { }
}
