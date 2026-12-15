namespace DeadCellsMultiplayerX.Server.Session.World.Heroes.Replication;

using DeadCellsMultiplayerX.Contracts.Snapshots;

internal static class ServerHeroStateMirror
{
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
