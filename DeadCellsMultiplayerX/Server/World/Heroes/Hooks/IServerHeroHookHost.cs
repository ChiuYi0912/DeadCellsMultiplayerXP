namespace DeadCellsMultiplayerX.Server.World.Heroes.Hooks;

using dc;
using dc.en;

/// <summary>该组 Hook 使用的宿主状态与操作。</summary>
internal interface IServerHeroHookHost
{
    bool IsClientHero(Entity entity);
    bool? GetMobTargetability(Entity entity, Mob? mob = null);
    void RunAsHero(Hero hero, Action original);
}
