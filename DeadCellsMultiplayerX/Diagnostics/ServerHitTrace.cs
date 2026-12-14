#if DEBUG
namespace DeadCellsMultiplayerX.Diagnostics;

using dc;
using dc.en;
using dc.tool.atk;
using DeadCellsMultiplayerX.Engine;
using Serilog;

internal static class ServerHitTrace
{
    internal static void Observe(HookGroup group) => group.Subscribe(
            () => Hook__AttackUtils.applyHitResult += TraceHit,
            () => Hook__AttackUtils.applyHitResult -= TraceHit);

    private static readonly ILogger Logger = Log.ForContext("SourceContext", "ServerHitTrace");

    private static void TraceHit(Hook__AttackUtils.orig_applyHitResult orig, AttackData atk, Entity target)
    {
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
        orig(atk, target);
    }
}
#endif
