namespace DeadCellsMultiplayerX.Server.Integration.Hooks;

using dc.libs.heaps.slib;
using DeadCellsMultiplayerX.Server.Session;

/// <summary>该组 Hook 使用的宿主状态与操作。</summary>
internal interface IServerLifecycleHookHost
{
    bool IsStopping { get; }
    bool HasSession { get; }
    string SavePath { get; }
    void RecordAtlas(SpriteLib spriteLib, string atlasPath);
    void AttachSession(ServerSession session);
}
