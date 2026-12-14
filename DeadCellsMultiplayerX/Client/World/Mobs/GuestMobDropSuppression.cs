namespace DeadCellsMultiplayerX.Client.World.Mobs;

using dc;
using dc.en;
using dc.en.inter;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Gameplay.Loot;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using NativePickup = dc.en.Loot;

internal sealed class GuestMobDropSuppression : ScopedEventReceiver, IOnMobDying, IOnExtendedMobDropCapture
{
    private readonly DropCapture<Entity> capture = new(static entity => entity is NativePickup or ItemDrop);

    public void RegisterHooks(HookGroup hooks)
    {
        this.capture.RegisterHooks(hooks);
        hooks.Subscribe(
            () => Hook_Mob.dropLoot += Hook_Mob_dropLoot,
            () => Hook_Mob.dropLoot -= Hook_Mob_dropLoot);
    }

    void IOnMobDying.OnMobDying(MobDeathContext death)
    {
        if (this.IsDisposed)
        {
            return;
        }

        death.Mob.loots?.resize(0);
        death.Mob.flawlessLoots?.resize(0);
        death.DiscardQueuedDrops();
        death.CaptureLootDrops(this.capture, static drop => drop.destroy());
    }

    void IOnExtendedMobDropCapture.OnExtendedMobDropCapture(MobDeathContext death)
    {
        if (!this.IsDisposed)
        {
            death.CaptureLootDrops(this.capture, static drop => drop.destroy());
        }
    }

    private static void Hook_Mob_dropLoot(Hook_Mob.orig_dropLoot _, Mob __) { }
}
