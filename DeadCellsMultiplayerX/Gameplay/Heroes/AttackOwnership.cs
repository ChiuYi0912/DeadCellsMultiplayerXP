namespace DeadCellsMultiplayerX.Gameplay.Heroes;

using dc;
using dc.en;
using dc.tool.atk;
using DeadCellsMultiplayerX.Engine;

internal sealed class AttackOwnership(
    Func<Entity, bool> ownsTarget, Action<Hook__AttackUtils.orig_hit, AttackData, Entity>? observe = null,
    Func<AttackData, bool>? ownsAttack = null)
{
    public void RegisterHooks(HookGroup hooks)
    {
        hooks.Subscribe(() => Hook__AttackUtils.hit += this.Hook__AttackUtils_hit,
            () => Hook__AttackUtils.hit -= this.Hook__AttackUtils_hit);
        hooks.Subscribe(() => Hook_Hero.applyAttackResult += this.Hook_Hero_applyAttackResult,
            () => Hook_Hero.applyAttackResult -= this.Hook_Hero_applyAttackResult);
        hooks.Subscribe(() => Hook_Hero.onDamage += this.Hook_Hero_onDamage,
            () => Hook_Hero.onDamage -= this.Hook_Hero_onDamage);
        hooks.Subscribe(() => Hook_Mob.applyAttackResult += this.Hook_Mob_applyAttackResult,
            () => Hook_Mob.applyAttackResult -= this.Hook_Mob_applyAttackResult);
    }

    private void Hook__AttackUtils_hit(Hook__AttackUtils.orig_hit orig, AttackData attack, Entity target)
    {
        var notOwnsTargetAndTarget = !ownsTarget(target) && (target is not Mob || ownsAttack?.Invoke(attack) != true);
        if (notOwnsTargetAndTarget)
        {
            return;
        }

        if (observe == null)
        {
            orig(attack, target);
        }
        else
        {
            observe(orig, attack, target);
        }
    }

    private void Hook_Hero_applyAttackResult(Hook_Hero.orig_applyAttackResult orig, Hero target, AttackData attack)
    {
        if (ownsTarget(target))
        {
            orig(target, attack);
        }
    }

    private void Hook_Mob_applyAttackResult(Hook_Mob.orig_applyAttackResult orig, Mob target, AttackData attack)
    {
        var ownsTargetOrOwnsAttackInvoke = ownsTarget(target) || ownsAttack?.Invoke(attack) == true;
        if (ownsTargetOrOwnsAttackInvoke)
        {
            orig(target, attack);
        }
    }

    private void Hook_Hero_onDamage(Hook_Hero.orig_onDamage orig, Hero target, AttackData attack)
    {
        if (ownsTarget(target))
        {
            orig(target, attack);
        }
    }
}
