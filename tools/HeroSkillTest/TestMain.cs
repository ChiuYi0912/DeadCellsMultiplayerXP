namespace DeadCellsMultiplayerX.Tools.HeroSkillTest;

using dc.en.hero;
using dc.pr;
using DeadCellsMultiplayerX.Client.Overrides;
using DeadCellsMultiplayerX.Client.Overrides.Weapons;
using ModCore.Mods;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using ModCore.Events.Interfaces.Game;

public class TestMain(ModInfo info) : ModBase(info), IOnGameExit, IDisposable
{
    private readonly HookGroup hooks = new();

    public override void Initialize()
    {
        base.Initialize();
        this.hooks.Subscribe(
            () => Hook__Beheaded.__constructor__ += this.Hook__Beheaded___constructor__,
            () => Hook__Beheaded.__constructor__ -= this.Hook__Beheaded___constructor__);
        OverridesHooks.Register(this.hooks);
    }

    void IOnGameExit.OnGameExit() => this.Dispose();

    public void Dispose()
    {
        this.hooks.Dispose();
        GC.SuppressFinalize(this);
    }

    private void Hook__Beheaded___constructor__(Hook__Beheaded.orig___constructor__ orig, Beheaded arg1, Game game)
    {
        orig(arg1, game);
        arg1.weaponsManager = new ClientWeaponsManager(arg1);
    }
}
