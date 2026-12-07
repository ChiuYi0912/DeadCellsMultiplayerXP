namespace DeadCellsMultiplayerX.Server.World.Mobs.Hooks;

using dc;
using dc.en;
using dc.libs;
using dc.pr;
using dc.tool.skill;
using HaxeProxy.Runtime;

/// <summary>该组 Hook 使用的宿主状态与操作。</summary>
internal interface IServerMobHookHost
{
    bool IsDisposed { get; }
    void RegisterMob(Mob mob, dc.level.Mob? descriptor, Level level);
    void UnregisterMob(Mob mob);
    void TryAttach(Mob mob);
    void Detach(Mob mob);
    void OnPreUpdate(Mob mob, Action original);
    bool OnFixedUpdate(Mob mob, Action original);
    void OnPostUpdate(Mob mob, Action original);
    void RunBossUpdate(Mob mob, Action original);
    void RunBossAttack(Mob mob, Action original);
    bool PrepareImpale(Mob mob, OldMobSkill skill, Func<Entity?, bool> original);
    void UpdateImpale(OldMobSkill skill, Action original);
    HlAction BindImpaleDelay(Delayer delayer, HlAction callback);
    bool OnBehaviourAi(Mob mob);
    bool OnAiLocked(Mob mob, Func<bool> original);
    void OnSkillPrepare(OldSkill skill, Entity? target, int? data);
    void OnSkillExecute(OldMobSkill skill);
    void OnSkillInterrupted(Mob mob, OldMobSkill skill);
}
