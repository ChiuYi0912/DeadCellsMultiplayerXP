namespace DeadCellsMultiplayerX.Tools.HeroSkillTest;

using dc.en.mob;
using dc.pr;
using DeadCellsMultiplayerX.Engine;
using IngameDebugConsole;
using ModCore.Events.Interfaces.Game;
using ModCore.Mods;

public class TestMain(ModInfo info) : ModBase(info), IOnGameExit, IDisposable
{
    private readonly HookGroup hooks = new();

    public override void Initialize()
    {
    }

    void IOnGameExit.OnGameExit() => this.Dispose();

    public void Dispose()
    {
        this.hooks.Dispose();
        GC.SuppressFinalize(this);
    }
}


public static class Test
{
    [ConsoleMethod("amazon", "")]
    public static void TestAmazon(TextWriter _)
    {
        var hero = Game.Class.ME.hero;
        var amazon = new AmazonTactic(hero._level, hero.cx, hero.cy, 10, 10, true);
        amazon.init();
    }
}
