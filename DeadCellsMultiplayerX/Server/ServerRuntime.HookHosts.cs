namespace DeadCellsMultiplayerX.Server;

using dc.cine;
using dc.libs.heaps.slib;
using dc.tool;
using DeadCellsMultiplayerX.Server.Integration.Hooks;
using DeadCellsMultiplayerX.Server.Session;

internal sealed partial class ServerRuntime
{
    bool IServerLifecycleHookHost.IsStopping => this.IsStopping;
    bool IServerLifecycleHookHost.HasSession => this.Session != null;
    string IServerLifecycleHookHost.SavePath => this.SavePath;
    void IServerLifecycleHookHost.RecordAtlas(SpriteLib spriteLib, string atlasPath)
        => this.SpriteLibToAtlas[spriteLib] = atlasPath;
    void IServerLifecycleHookHost.AttachSession(ServerSession session) => this.AttachSession(session);

    void IServerLevelHookHost.OnLevelLoading(LevelTransition transition) => this.Worlds?.OnLevelLoading(transition);
    void IServerLevelHookHost.RegisterAreaAffect(LevelAreaAffect areaAffect)
        => this.Worlds?.CurrentWorld?.AreaAffects.Register(areaAffect);
}
