namespace DeadCellsMultiplayerX.Server.Integration.Hooks;

using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using dc;
using dc.en;
using dc.tool.atk;
using Serilog;

/// <summary>
/// 战斗结算 Hook 注册与原生回调。
/// </summary>
internal sealed class ServerCombatHooks
{
    internal void RegisterHooks(HookGroup group) => group.Subscribe(
            () => Hook__AttackUtils.applyHitResult += this.Hook__AttackUtils_applyHitResult,
            () => Hook__AttackUtils.applyHitResult -= this.Hook__AttackUtils_applyHitResult);

    private static readonly ILogger Logger =
        Log.ForContext("SourceContext", "ServerCombatHooks");

    private void Hook__AttackUtils_applyHitResult(
        Hook__AttackUtils.orig_applyHitResult orig,
        AttackData atk,
        Entity target)
    {
#if DEBUG
        var gameHero = dc.pr.Game.Class.ME?.hero;
        if (atk?.source is Hero hero
            && !ReferenceEquals(hero, gameHero)
            && target is Mob mob)
        {
            Logger.Information(
                "Ghost attack hit: source={Source} target={Target} " +
                "finalDmg={FinalDmg} hit={HitResult} targetLife={Life}",
                hero.type, mob.GetType().Name,
                atk.finalDmg, atk.hitResult, mob.life);
        }
#endif
        orig(atk, target);
    }
}
