namespace DeadCellsMultiplayerX.Server.Integration.Hooks;

using dc.libs.heaps.slib;
using DeadCellsMultiplayerX.Server.Session;

internal interface IServerLifecycleHookHost
{
    bool IsStopping { get; }
    bool HasSession { get; }
    string SavePath { get; }
    void RecordAtlas(SpriteLib spriteLib, string atlasPath);
    void AttachSession(ServerSession session);
}
