namespace DeadCellsMultiplayerX.Client.Guest.Session;

using DeadCellsMultiplayerX.Contracts.Lobby;

/// <summary>客机游戏会话使用的宿主信息、游戏线程上下文与退出操作。</summary>
internal interface IGuestGameSessionHost
{
    string LocalGuid { get; }

    bool IsDisposed { get; }

    LobbyInfo LobbyInfo { get; }

    SynchronizationContext GameContext { get; }

    CancellationToken StopToken { get; }

    void RequestStop(bool returnToMenu);


}
