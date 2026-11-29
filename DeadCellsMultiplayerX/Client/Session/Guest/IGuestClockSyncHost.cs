namespace DeadCellsMultiplayerX.Client.Session.Guest;

/// <summary>客机时钟采样使用的会话状态、游戏线程上下文与时间查询。</summary>
internal interface IGuestClockSyncHost
{
    bool IsDisposed { get; }
    bool CanRequestServerTime { get; }
    SynchronizationContext GameContext { get; }
    Task<long> RequestServerTimeAsync();
}
