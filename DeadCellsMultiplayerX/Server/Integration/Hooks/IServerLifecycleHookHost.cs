namespace DeadCellsMultiplayerX.Server.Integration.Hooks;

using DeadCellsMultiplayerX.Server.Session;

internal interface IServerLifecycleHookHost
{
    bool IsStopping { get; }
    bool HasSession { get; }
    string SavePath { get; }
    void AttachSession(ServerSession session);
}
