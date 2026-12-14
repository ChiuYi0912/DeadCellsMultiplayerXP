namespace DeadCellsMultiplayerX.Client.UI;

using dc.pr;
using DeadCellsMultiplayerX.Client.Integration.Events;
using DeadCellsMultiplayerX.Client.Session;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Engine;
using HaxeProxy.Runtime;
using ModCore.Events;
using ModCore.Utilities;

internal sealed class LobbyTitleScreen(ClientRuntime client) : IOnClientConnectionClosed
{
    internal void RegisterHooks(HookGroup group)
    {
        group.Listen(this);
        group.Subscribe(
            () => Hook_TitleScreen.onDispose += CloseLobbyMenu,
            () => Hook_TitleScreen.onDispose -= CloseLobbyMenu);
        group.Subscribe(
            () => Hook_TitleScreen.mainMenu += this.AddLobbyEntry,
            () => Hook_TitleScreen.mainMenu -= this.AddLobbyEntry);
    }

    void IOnClientConnectionClosed.OnClientConnectionClosed(bool returnToMenu)
    {
        if (returnToMenu)
        {
            dc.Boot.Class.ME.returnToMainMenu();
        }
    }

    private static void CloseLobbyMenu(Hook_TitleScreen.orig_onDispose orig, TitleScreen self)
    {
        orig(self);
        EventSystem.BroadcastEvent<IOnLobbyMenuDisposed>();
    }

    private void AddLobbyEntry(
        Hook_TitleScreen.orig_mainMenu orig, TitleScreen self)
    {
        orig(self);

        const int index = 1;

        var color = (255 << 16) | (215 << 8) | 0;
        self.addMenu("Online".AsHaxeString(), this.OpenLobby, null, null, Ref<int>.From(ref color));

        var wrapper = self.menuItemsWrapper;
        var menu = wrapper.children.getDyn(wrapper.children.length - 1);
        wrapper.removeChild(menu);
        wrapper.addChildAt(menu, index);

        var item = self.menuItems.pop();
        self.menuItems.insert(index, item);

        self.fControlLabel.reflow();
        self.select(0, default);

#if DEBUG
        DebugLauncher.TriggerAutoJoin();
#endif
    }

    private void OpenLobby()
    {
        if (EventSystem.FindReceivers<LobbyMenuX>().Any(menu => !menu.IsDisposed))
        {
            return;
        }

        _ = new LobbyMenuX(client, TitleScreen.Class.ME);
    }
}
