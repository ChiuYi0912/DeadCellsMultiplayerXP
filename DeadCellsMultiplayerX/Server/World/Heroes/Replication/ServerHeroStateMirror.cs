namespace DeadCellsMultiplayerX.Server.World.Heroes.Replication;

using DeadCellsMultiplayerX.Contracts.Snapshots;

/// <summary>
/// 把客户端上传的 HeroDynamic 镜像到服务端 Ghost。
/// </summary>
internal static class ServerHeroStateMirror
{
    /// <summary>
    /// 应用位置、关卡和原生占位生命。
    /// </summary>
    public static void SyncFromSnapshot(ServerHero hero, HeroDynamic state)
    {
        hero.SetTransform(
            state.Pos.CX,
            state.Pos.CY,
            state.Pos.XR,
            state.Pos.XY,
            state.Pos.DIR,
            state.Pos.DX,
            state.Pos.DY);
        if (hero.IsAlive)
        {
            hero.SyncLevel();
            hero.RestorePlaceholderLife();
        }
    }
}
