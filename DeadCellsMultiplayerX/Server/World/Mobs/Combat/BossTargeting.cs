namespace DeadCellsMultiplayerX.Server.World.Mobs.Combat;

using dc;
using dc.en.mob.boss;
using dc.en.mob.boss.giant;
using dc.libs;
using dc.tool.skill;
using DeadCellsMultiplayerX.Engine;
using HaxeProxy.Runtime;

internal sealed class BossTargeting(MobTargeting aggro)
{
    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_KingsHand.preUpdate += this.Hook_KingsHand_preUpdate,
            () => Hook_KingsHand.preUpdate -= this.Hook_KingsHand_preUpdate);
        group.Subscribe(
            () => Hook_Giant.preUpdate += this.Hook_Giant_preUpdate,
            () => Hook_Giant.preUpdate -= this.Hook_Giant_preUpdate);
        group.Subscribe(
            () => Hook_Giant.postUpdate += this.Hook_Giant_postUpdate,
            () => Hook_Giant.postUpdate -= this.Hook_Giant_postUpdate);
        group.Subscribe(
            () => Hook_Giant.applyLaser += this.Hook_Giant_applyLaser,
            () => Hook_Giant.applyLaser -= this.Hook_Giant_applyLaser);
        group.Subscribe(
            () => Hook_HandBase.preUpdate += this.Hook_HandBase_preUpdate,
            () => Hook_HandBase.preUpdate -= this.Hook_HandBase_preUpdate);
        group.Subscribe(
            () => Hook_HandBase.updateStomp += this.Hook_HandBase_updateStomp,
            () => Hook_HandBase.updateStomp -= this.Hook_HandBase_updateStomp);
        group.Subscribe(
            () => Hook_Beholder.behaviourAi += this.Hook_Beholder_behaviourAi,
            () => Hook_Beholder.behaviourAi -= this.Hook_Beholder_behaviourAi);
        group.Subscribe(
            () => Hook_Beholder.postUpdate += this.Hook_Beholder_postUpdate,
            () => Hook_Beholder.postUpdate -= this.Hook_Beholder_postUpdate);
        group.Subscribe(
            () => Hook_MamaTick.fixedUpdate += this.Hook_MamaTick_fixedUpdate,
            () => Hook_MamaTick.fixedUpdate -= this.Hook_MamaTick_fixedUpdate);
        group.Subscribe(
            () => Hook_MamaTick.postUpdate += this.Hook_MamaTick_postUpdate,
            () => Hook_MamaTick.postUpdate -= this.Hook_MamaTick_postUpdate);
        group.Subscribe(
            () => Hook_Delayer.addS += this.Hook_Delayer_addS,
            () => Hook_Delayer.addS -= this.Hook_Delayer_addS);
        group.Subscribe(
            () => Hook_Queen.checkDashHit += this.Hook_Queen_checkDashHit,
            () => Hook_Queen.checkDashHit -= this.Hook_Queen_checkDashHit);
        group.Subscribe(
            () => Hook_Queen.detectedUrgentThreat += this.Hook_Queen_detectedUrgentThreat,
            () => Hook_Queen.detectedUrgentThreat -= this.Hook_Queen_detectedUrgentThreat);
    }

    private void Hook_KingsHand_preUpdate(Hook_KingsHand.orig_preUpdate orig, KingsHand self)
        => aggro.RunBossUpdate(self, () => orig(self));

    private void Hook_Giant_preUpdate(Hook_Giant.orig_preUpdate orig, Giant self)
        => aggro.RunBossUpdate(self, () => orig(self));

    private void Hook_Giant_postUpdate(Hook_Giant.orig_postUpdate orig, Giant self)
        => aggro.RunBossUpdate(self, () => orig(self));

    private void Hook_Giant_applyLaser(Hook_Giant.orig_applyLaser orig, Giant self,
        double fromX, double fromY, double toX, int dir)
        => aggro.RunBossAttack(self, () => orig(self, fromX, fromY, toX, dir));

    private void Hook_HandBase_preUpdate(Hook_HandBase.orig_preUpdate orig, HandBase self)
        => aggro.RunBossUpdate(self, () => orig(self));

    private void Hook_HandBase_updateStomp(Hook_HandBase.orig_updateStomp orig, HandBase self)
        => aggro.RunBossUpdate(self, () => orig(self));

    private void Hook_Beholder_behaviourAi(Hook_Beholder.orig_behaviourAi orig, Beholder self)
        => aggro.RunBossUpdate(self, () => orig(self));

    private void Hook_Beholder_postUpdate(Hook_Beholder.orig_postUpdate orig, Beholder self)
        => aggro.RunBossUpdate(self, () => orig(self));

    private void Hook_MamaTick_fixedUpdate(Hook_MamaTick.orig_fixedUpdate orig, MamaTick self)
        => aggro.RunBossUpdate(self, () => orig(self));

    private void Hook_MamaTick_postUpdate(Hook_MamaTick.orig_postUpdate orig, MamaTick self)
        => aggro.RunBossUpdate(self, () => orig(self));

    private void Hook_Delayer_addS(Hook_Delayer.orig_addS orig, Delayer self, String? id, HlAction callback, double seconds)
    {
        // Impale schedules its position-dependent warning and release on the caster's Delayer.
        var idIsMissingAndSecondsMatches05 = id == null && seconds == 0.5;
        if (idIsMissingAndSecondsMatches05)
        {
            callback = aggro.BindImpaleDelay(self, callback);
        }
        orig(self, id, callback, seconds);
    }

    private void Hook_Queen_checkDashHit(Hook_Queen.orig_checkDashHit orig, Queen self)
        => aggro.RunBossUpdate(self, () => orig(self));

    private bool Hook_Queen_detectedUrgentThreat(Hook_Queen.orig_detectedUrgentThreat orig, Queen self)
    {
        var detected = false;
        aggro.RunBossAttack(self, () => detected = orig(self));
        return detected;
    }

    internal static bool IsMamaTickImpale(MamaTick owner, OldMobSkill skill)
    {
        var id = owner.impaleInf?.id;
        return id != null && id.ToString() == skill.id?.ToString();
    }
}
