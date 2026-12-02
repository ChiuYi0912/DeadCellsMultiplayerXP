namespace DeadCellsMultiplayerX.Client.World.Loot;

using dc.en;
using dc.en.inter;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using NativeGoldNugget = dc.en.inter.GoldNugget;

/// <summary>Sends gold nugget interactions to the server.</summary>
internal sealed class GuestGoldNuggetHooks(GuestGameSession session)
{
    public void RegisterHooks(HookGroup hooks)
    {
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
        self.life = Math.Max(self.life, 1);
        session.ClientWorld?.RequestGoldNugget(self);
    }

    private void Hook_GoldNugget_onActivate(Hook_GoldNugget.orig_onActivate orig, NativeGoldNugget self, Hero by, bool lp)
    {
        if (ReferenceEquals(by, GuestGameSession.Game?.hero))
        {
            session.ClientWorld?.RequestGoldNugget(self);
        }
    }
}
