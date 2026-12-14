namespace DeadCellsMultiplayerX.Client.Session.Guest;

using DeadCellsMultiplayerX.Contracts.Lobby;

/// <summary>客机游戏会话使用的宿主信息、游戏线程上下文与退出操作。</summary>
internal interface IGuestGameSessionHost
{
    string LocalGuid { get; }

    LobbyInfo LobbyInfo { get; }

    SynchronizationContext GameContext { get; }

    bool IsDisposed { get; }

    CancellationToken StopToken { get; }

    void RequestStop(bool returnToMenu);

    void SetSave(byte[] Data);
}
