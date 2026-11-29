namespace DeadCellsMultiplayerX.Server.World.Heroes;

using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using dc;
using dc.en;
using dc.tool.atk;

/// <summary>
/// Hero Hook 注册与原生回调：服务端客户端 Hero 的更新、伤害与颜色。
/// </summary>
internal sealed class ServerHeroHooks(IServerHeroHookHost host)
{
    private readonly IServerHeroHookHost host = host;

    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_Hero.fixedUpdate += this.Hook_Hero_fixedUpdate,
            () => Hook_Hero.fixedUpdate -= this.Hook_Hero_fixedUpdate);
        group.Subscribe(
            () => Hook_Hero.postUpdate += this.Hook_Hero_postUpdate,
            () => Hook_Hero.postUpdate -= this.Hook_Hero_postUpdate);
        group.Subscribe(
            () => Hook_Hero.onDamage += this.Hook_Hero_onDamage,
            () => Hook_Hero.onDamage -= this.Hook_Hero_onDamage);
        group.Subscribe(
            () => Hook_Hero.canBeHitBy += this.Hook_Hero_canBeHitBy,
            () => Hook_Hero.canBeHitBy -= this.Hook_Hero_canBeHitBy);
        group.Subscribe(
            () => Hook_Hero.initColorMap += this.Hook_Hero_initColorMap,
            () => Hook_Hero.initColorMap -= this.Hook_Hero_initColorMap);
        group.Subscribe(
            () => Hook_Entity.canBeDetected += this.Hook_Entity_canBeDetected,
            () => Hook_Entity.canBeDetected -= this.Hook_Entity_canBeDetected);
    }
    private void Hook_Hero_fixedUpdate(Hook_Hero.orig_fixedUpdate orig, Hero self)
    {
        if (this.host.IsClientHero(self))
        {
            this.host.RunAsHero(self, () => orig(self));
        }
        else
        {
            orig(self);
        }
    }

    private void Hook_Hero_postUpdate(Hook_Hero.orig_postUpdate orig, Hero self)
    {
        if (this.host.IsClientHero(self))
        {
            this.host.RunAsHero(self, () => orig(self));
        }
        else
        {
            orig(self);
        }
    }

    private void Hook_Hero_onDamage(Hook_Hero.orig_onDamage orig, Hero self, AttackData atk)
    {
        if (this.host.IsClientHero(self))
        {
            this.host.RunAsHero(self, () => orig(self, atk));
        }
        else
        {
            orig(self, atk);
        }
    }

    /// <summary>
    /// 服务端 Ghost 不参与暂停/电影状态判断，否则原版 updateThreat 会反复清目标。
    /// </summary>
    private bool Hook_Hero_canBeHitBy(Hook_Hero.orig_canBeHitBy orig, Hero self, Entity by)
    {
        if (this.host.IsClientHero(self))
        {
            return !self.destroyed && self.life > 0;
        }

        return orig(self, by);
    }

    private void Hook_Hero_initColorMap(Hook_Hero.orig_initColorMap orig, Hero self) => orig(self);

    private bool Hook_Entity_canBeDetected(Hook_Entity.orig_canBeDetected orig, Entity self)
        => this.host.IsClientHero(self) ? !self.destroyed : orig(self);
}
