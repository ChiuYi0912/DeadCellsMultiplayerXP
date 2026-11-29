namespace DeadCellsMultiplayerX.Server.World.Heroes;

using dc.tool.atk;
using dc.tool.weap;

/// <summary>该组 Hook 使用的宿主状态与操作。</summary>
internal interface IServerShieldHookHost
{
    void OnShieldBlock(BaseShield shield, AttackData? sourceAttack, bool fullParry);
    void OnShieldCounter(BaseShield shield, AttackData? sourceAttack, bool fullParry);
}
