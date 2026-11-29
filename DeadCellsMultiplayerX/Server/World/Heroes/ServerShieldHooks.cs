namespace DeadCellsMultiplayerX.Server.World.Heroes;

using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using dc.en;
using dc.tool.atk;
using dc.tool.weap;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;

/// <summary>
/// 盾牌 Hook 注册与原生回调。
/// </summary>
internal sealed class ServerShieldHooks(IServerShieldHookHost host)
{
    private readonly IServerShieldHookHost host = host;

    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_BaseShield.counterGrenade += this.Hook_BaseShield_counterGrenade,
            () => Hook_BaseShield.counterGrenade -= this.Hook_BaseShield_counterGrenade);
        group.Subscribe(
            () => Hook_BaseShield.onShieldBlock += this.Hook_BaseShield_onShieldBlock,
            () => Hook_BaseShield.onShieldBlock -= this.Hook_BaseShield_onShieldBlock);
        group.Subscribe(
            () => Hook_BaseShield.shieldCounterAttack += this.Hook_BaseShield_shieldCounterAttack,
            () => Hook_BaseShield.shieldCounterAttack -= this.Hook_BaseShield_shieldCounterAttack);
    }
    private void Hook_BaseShield_counterGrenade(
        Hook_BaseShield.orig_counterGrenade orig,
        BaseShield self,
        Grenade source) => ShieldGrenadeCounter.Run(self, () => orig(self, source));

    private void Hook_BaseShield_onShieldBlock(
        Hook_BaseShield.orig_onShieldBlock orig,
        BaseShield self,
        AttackData sourceAtk,
        bool fullParry)
    {
        orig(self, sourceAtk, fullParry);

        this.host.OnShieldBlock(self, sourceAtk, fullParry);
    }

    private void Hook_BaseShield_shieldCounterAttack(
        Hook_BaseShield.orig_shieldCounterAttack orig,
        BaseShield self,
        AttackData sourceAtk,
        bool fullParry)
    {
        orig(self, sourceAtk, fullParry);

        this.host.OnShieldCounter(self, sourceAtk, fullParry);
    }
}
