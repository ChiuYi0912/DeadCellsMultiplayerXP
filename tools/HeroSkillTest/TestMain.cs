namespace DeadCellsMultiplayerX.Tools.HeroSkillTest;

using DeadCellsMultiplayerX.Engine;
using dc.en;
using dc.tool.skill;
using ModCore.Events.Interfaces.Game;
using ModCore.Mods;
using Serilog;

public class TestMain(ModInfo info) : ModBase(info), IOnGameExit, IDisposable
{
    private readonly HookGroup hooks = new();

    public override void Initialize()
    {
        base.Initialize();
        this.hooks.Subscribe(
            () => Hook_OldSkill.prepare += Hook_OldSkill_prepare,
            () => Hook_OldSkill.prepare -= Hook_OldSkill_prepare);
    }

    void IOnGameExit.OnGameExit() => this.Dispose();

    public void Dispose()
    {
        this.hooks.Dispose();
        GC.SuppressFinalize(this);
    }

    private static bool Hook_OldSkill_prepare(Hook_OldSkill.orig_prepare orig, OldSkill skill, int? data)
    {
        var accepted = orig(skill, data);
        var skillNow = skill.owner is Hero;
        if (skillNow)
        {
            Log.Information("Native Hero skill preparation: {Skill}, accepted={Accepted}", skill.id?.ToString(), accepted);
        }
        return accepted;
    }
}
