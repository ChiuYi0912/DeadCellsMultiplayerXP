namespace DeadCellsMultiplayerX.Engine.Adapters.Mobs.Death;

using dc;
using dc.en;
using dc.en.mob;
using dc.tool.atk;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using ModCore.Events;

internal static class MobDeathHooks
{
    public static void Register(HookGroup hooks)
    {
        hooks.Subscribe(
            () => Hook_Mob.onDie += Hook_Mob_onDie,
            () => Hook_Mob.onDie -= Hook_Mob_onDie
        );
        hooks.Subscribe(
            () => Hook_AmazonBase.applyAttackResult += Hook_AmazonBase_applyAttackResult,
            () => Hook_AmazonBase.applyAttackResult -= Hook_AmazonBase_applyAttackResult
        );
        hooks.Subscribe(
            () => Hook_Entity.kill += Hook_Entity_kill,
            () => Hook_Entity.kill -= Hook_Entity_kill
        );
    }

    public static void InvokeNativeDeath(Mob mob)
    {
        if (mob is AmazonBase amazon)
        {
            CaptureAmazonDeathDrops(amazon, amazon.onDie);
        }
        else
        {
            mob.onDie();
        }
    }

    private static void Hook_Mob_onDie(Hook_Mob.orig_onDie orig, Mob self)
    {
        var suppression = EventSystem.BroadcastEvent<IOnMobDeathRequested, Mob, bool>(self);
        if (suppression.HasValue && suppression.Value)
        {
            return;
        }

        var death = new MobDeathContext(self);
        EventSystem.BroadcastEvent<IOnMobDying, MobDeathContext>(death);

        RunNativeDeath(orig, death);
        EventSystem.BroadcastEvent<IOnMobDied, Mob>(self);
    }

    private static void RunNativeDeath(Hook_Mob.orig_onDie orig, MobDeathContext death)
    {
        var (game, hero) = death.HeroContext;
        using var heroScope = HeroContextScope.Enter(game, hero);
        var completeDropQueue = death.CompleteDropQueue;
        var level = completeDropQueue is null ? null : death.Mob._level;
        var firstQueuedDrop = level?.newLoots?.length ?? 0;
        using var equipment = death.BeginEquipmentCapture();
        using (var loot = death.BeginLootCapture())
        {
            orig(death.Mob);
            completeDropQueue?.Invoke(level, firstQueuedDrop);
            loot?.NotifyCreated();
        }

        equipment?.NotifyCreated();
    }

    private static void Hook_AmazonBase_applyAttackResult(
        Hook_AmazonBase.orig_applyAttackResult orig, AmazonBase self, AttackData attack)
        => CaptureAmazonDeathDrops(self, () => orig(self, attack));

    private static void Hook_Entity_kill(Hook_Entity.orig_kill orig, Entity self)
    {
        if (self is AmazonBase amazon)
        {
            CaptureAmazonDeathDrops(amazon, () => orig(self));
        }
        else
        {
            orig(self);
        }
    }

    private static void CaptureAmazonDeathDrops(AmazonBase mob, Action original)
    {
        var death = new MobDeathContext(mob);
        EventSystem.BroadcastEvent<IOnExtendedMobDropCapture, MobDeathContext>(death);
        using var loot = death.BeginLootCapture();
        original();
        loot?.NotifyCreated();
    }
}
