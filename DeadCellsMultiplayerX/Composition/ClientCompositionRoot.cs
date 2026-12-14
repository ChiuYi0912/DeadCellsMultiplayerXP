namespace DeadCellsMultiplayerX.Composition;

using DeadCellsMultiplayerX.Client.Session;
using DeadCellsMultiplayerX.Client.UI;
using DeadCellsMultiplayerX.Client.World.Heroes.Local;
using DeadCellsMultiplayerX.Client.World.Heroes.Remote;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Foundation.Processes;
using DeadCellsMultiplayerX.Gameplay.Mobs;

/// <summary>Connects the lobby and native game entry points for the client process.</summary>
internal static class ClientCompositionRoot
{
    public static void Start(HookGroup hooks)
    {
        var client = new ClientRuntime(new ServerWorkerProcessLauncher());
        MobDeath.Register(hooks);
        new LobbyTitleScreen(client).RegisterHooks(hooks);
        LocalHeroTracker.RegisterPostUpdate(hooks);
        RemoteHeroAppearance.RegisterGlowSupport(hooks);
    }
}
