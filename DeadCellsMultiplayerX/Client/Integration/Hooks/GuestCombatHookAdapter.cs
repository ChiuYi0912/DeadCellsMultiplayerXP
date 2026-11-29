namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

using DeadCellsMultiplayerX.Client.Presentation.Combat;
using DeadCellsMultiplayerX.Client.World.Heroes.Remote;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using dc.en;
using dc.hl.types;
using dc.tool.atk;
using dc.tool.weap;
using dc.tool;
using dc;

internal sealed class GuestCombatHookAdapter(IGuestCombatHookHost host)
{
    private readonly IGuestCombatHookHost host = host;

    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_Power.update += Hook_Power_update,
            () => Hook_Power.update -= Hook_Power_update);

        group.Subscribe(
            () => Hook__AttackUtils.applyHitResult += this.Hook__AttackUtils_applyHitResult,
            () => Hook__AttackUtils.applyHitResult -= this.Hook__AttackUtils_applyHitResult);

        group.Subscribe(
            () => Hook__AttackUtils.postHitResultUpdate += Hook__AttackUtils_postHitResultUpdate,
            () => Hook__AttackUtils.postHitResultUpdate -= Hook__AttackUtils_postHitResultUpdate);

        group.Subscribe(
            () => Hook__AttackUtils.createFromHeroAndHit += this.Hook__AttackUtils_createFromHeroAndHit,
            () => Hook__AttackUtils.createFromHeroAndHit -= this.Hook__AttackUtils_createFromHeroAndHit);

        group.Subscribe(
            () => Hook_LevelAreaAffect.init += this.Hook_LevelAreaAffect_init,
            () => Hook_LevelAreaAffect.init -= this.Hook_LevelAreaAffect_init);

        group.Subscribe(
            () => Hook_LevelAreaAffect.applyAnotherAffect += this.Hook_LevelAreaAffect_applyAnotherAffect,
            () => Hook_LevelAreaAffect.applyAnotherAffect -= this.Hook_LevelAreaAffect_applyAnotherAffect);

        group.Subscribe(
            () => Hook_BaseShield.counterGrenade += Hook_BaseShield_counterGrenade,
            () => Hook_BaseShield.counterGrenade -= Hook_BaseShield_counterGrenade);
    }
    private static void Hook_BaseShield_counterGrenade(
        Hook_BaseShield.orig_counterGrenade orig,
        BaseShield self,
        Grenade source) => ShieldGrenadeCounter.Run(self, () => orig(self, source));

    private void Hook__AttackUtils_applyHitResult(
        Hook__AttackUtils.orig_applyHitResult orig,
        AttackData atk,
        Entity target)
    {
        if (HitPresentationScope.IsActive || ClientHeroPresentation.IsSource(atk))
        {
            if (target is Mob presentationMob
                && atk != null
                && atk.isSuccess())
            {
                this.host.Combat.PlayHitVisual(atk, presentationMob);
            }

            return;
        }

        if (target is Mob mob && this.host.IsRemoteMob(mob))
        {
            if (atk != null && atk.isSuccess())
            {
                this.host.Combat.PlayHitVisual(atk, mob);
            }

            return;
        }

        orig(atk, target);
    }

    private static void Hook__AttackUtils_postHitResultUpdate(
        Hook__AttackUtils.orig_postHitResultUpdate orig,
        AttackData atk,
        Entity target) => orig(atk, target);

    /// <summary>
    /// 拦截本地伤害。
    /// </summary>
    private AttackData Hook__AttackUtils_createFromHeroAndHit(
        Hook__AttackUtils.orig_createFromHeroAndHit orig,
        Entity parent,
        object baseDmg,
        int? data,
        Entity target)
    {
        var remoteTarget = target is RemoteHero
            || (target is Mob mob && this.host.IsRemoteMob(mob));

        if (parent == null && remoteTarget)
        {
            return null!;
        }

        return orig(parent, baseDmg, data, target);
    }

    /// <summary>
    /// 只允许服务端快照应用 LevelAreaAffect。
    /// </summary>
    private void Hook_LevelAreaAffect_init(
        Hook_LevelAreaAffect.orig_init orig,
        LevelAreaAffect self,
        int x,
        int y,
        double durationS,
        int a,
        double aDurationS,
        double aValue,
        ArrayObj affixes)
    {
        if (!this.host.IsApplyingServerAreaAffect)
        {
            return;
        }

        orig(self, x, y, durationS, a, aDurationS, aValue, affixes);
    }

    /// <summary>
    /// 只允许服务端快照应用。
    /// </summary>
    private void Hook_LevelAreaAffect_applyAnotherAffect(
        Hook_LevelAreaAffect.orig_applyAnotherAffect orig,
        LevelAreaAffect self,
        double a,
        int aDurationS,
        double aValue,
        double affixes,
        ArrayObj prev)
    {
        if (!this.host.IsApplyingServerAreaAffect)
        {
            return;
        }

        orig(self, a, aDurationS, aValue, affixes, prev);
    }

    private static void Hook_Power_update(Hook_Power.orig_update orig, Power self)
    {
        if (self == null)
        {
            return;
        }

        var owner = self.owner;
        if (owner == null || owner._level == null)
        {
            try
            {
                self.destroy();
            }
            catch
            {
                // 无法安全销毁时跳过 update
            }

            return;
        }

        orig(self);
    }
}
