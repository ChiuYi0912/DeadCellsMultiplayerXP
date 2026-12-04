namespace DeadCellsMultiplayerX.Server.World.Heroes.Replication;

using DeadCellsMultiplayerX.Contracts.Snapshots;

/// <summary>
/// 把客户端上传的 HeroDynamic 镜像到服务端 Ghost。
/// </summary>
internal static class ServerHeroStateMirror
{
    /// <summary>
    /// 应用位置、等级与生命状态；返回该 Ghost 是否可参与战斗。
    /// </summary>
    public static bool SyncFromSnapshot(ServerHero hero, HeroDynamic state)
    {
        hero.SetTransform(
            state.Pos.CX,
            state.Pos.CY,
            state.Pos.XR,
            state.Pos.XY,
            state.Pos.DIR,
            state.Pos.DX,
            state.Pos.DY);
        if (!hero.IsAlive)
        {
            return false;
        }
        hero.SyncLevel();
        hero.RestorePlaceholderLife();

        var combat = !state.IsDead && state.Life > 0;
        hero.SetCombatEnabled(combat);
        return combat;
    }
}
