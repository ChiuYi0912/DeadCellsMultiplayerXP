namespace DeadCellsMultiplayerX.Server.World.Mobs.Behavior;

using dc.en;
using dc.pr;
using dc.tool.atk;
using dc.tool.skill;

/// <summary>该组 Hook 使用的宿主状态与操作。</summary>
internal interface IServerMobHookHost
{
    bool IsDisposed { get; }
    void RegisterMob(Mob mob, dc.level.Mob? descriptor, Level level);
    void MarkMobDead(Mob mob);
    void UnregisterMob(Mob mob);
    void TryAttach(Mob mob);
    void Detach(Mob mob);
    void OnMobDied(Mob mob, Action original);
    void OnPreUpdate(Mob mob, Action original);
    bool OnFixedUpdate(Mob mob, Action original);
    void OnPostUpdate(Mob mob, Action original);
    void OnDamage(Mob mob, AttackData attack, Action original);
    bool OnBehaviourAi(Mob mob);
    bool OnAiLocked(Mob mob, Func<bool> original);
    void OnSkillPrepare(OldSkill skill, int? data);
    void OnSkillExecute(OldMobSkill skill);
}
