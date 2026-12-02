namespace DeadCellsMultiplayerX.Client.World.Loot;

using dc;
using dc.en;
using dc.en.inter;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Engine.Adapters.Entities;
using DeadCellsMultiplayerX.Engine.Adapters.Loot;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Death;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using NativeGoldNugget = dc.en.inter.GoldNugget;

/// <summary>Suppresses local copies of replicated resources and sends gold nugget interactions to the server.</summary>
internal sealed class GuestLootGenerationHooks(GuestGameSession session) : ScopedEventReceiver, IOnMobDying
{
    private readonly NativeDropCapture<Entity> capture = new(NativeLoot.IsResource);

    public void RegisterHooks(HookGroup hooks)
    {
        this.capture.RegisterHooks(hooks);
        hooks.Subscribe(
            () => Hook_Mob.dropLoot += this.Hook_Mob_dropLoot,
            () => Hook_Mob.dropLoot -= this.Hook_Mob_dropLoot
        );
        hooks.Subscribe(
            () => Hook_GoldNugget.onDie += this.Hook_GoldNugget_onDie,
            () => Hook_GoldNugget.onDie -= this.Hook_GoldNugget_onDie
        );
        hooks.Subscribe(
            () => Hook_GoldNugget.onActivate += this.Hook_GoldNugget_onActivate,
            () => Hook_GoldNugget.onActivate -= this.Hook_GoldNugget_onActivate
        );
    }

    private void Hook_GoldNugget_onDie(Hook_GoldNugget.orig_onDie orig, NativeGoldNugget self)
    {
        self.life = System.Math.Max(self.life, 1);
        session.ClientWorld?.RequestGoldNugget(self);
    }

    private void Hook_GoldNugget_onActivate(Hook_GoldNugget.orig_onActivate orig, NativeGoldNugget self, Hero by, bool lp)
    {
        if (ReferenceEquals(by, GuestGameSession.Game?.hero))
        {
            session.ClientWorld?.RequestGoldNugget(self);
        }
    }

    void IOnMobDying.OnMobDying(MobDeathContext death)
    {
        if (!this.IsDisposed && session.ClientWorld?.GetMobNetId(death.Mob) is > 0)
        {
            death.CaptureResourceDrops(this.capture, drop =>
            {
                if (!this.IsDisposed)
                {
                    drop.destroy();
                }
            });
        }
    }

    private void Hook_Mob_dropLoot(Hook_Mob.orig_dropLoot orig, Mob self)
    {
        var level = self._level;
        var first = level?.newLoots?.length ?? 0;
        var replicated = session.ClientWorld?.GetMobNetId(self) is > 0;
        orig(self);
        if (replicated)
        {
            NativeDropQueue.RemoveMatching(level, first, NativeLoot.IsSharedDelayedDrop);
        }
    }
}
