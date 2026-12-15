namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels;

using dc.en.inter;
using dc.en;
using dc.pr;
using dc;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Gameplay.Loot;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using NativePickup = dc.en.Loot;

internal sealed class GuestMobs : ScopedEventReceiver,
    IOnMobDying, IOnExtendedMobDropCapture
{
    private Level? placing;
    private readonly HookGroup hooks = new();
    private readonly DropCapture<Entity> drops = new(static entity => entity is NativePickup or ItemDrop);

    internal GuestMobs()
    {
        this.hooks.Subscribe(
            () => Hook_Level.attachMobs += this.PopulateLevel,
            () => Hook_Level.attachMobs -= this.PopulateLevel);
        this.hooks.Subscribe(
            () => Hook_Level.attachMob += this.AttachMob,
            () => Hook_Level.attachMob -= this.AttachMob);
    }

    protected override void OnDispose()
    {
        this.hooks.Dispose();
        this.drops.Dispose();
    }

    void IOnMobDying.OnMobDying(MobDeathContext death)
        => this.SuppressDrops(death, discardQueuedDrops: true);

    void IOnExtendedMobDropCapture.OnExtendedMobDropCapture(MobDeathContext death)
        => this.SuppressDrops(death, discardQueuedDrops: false);

    private void SuppressDrops(MobDeathContext death, bool discardQueuedDrops)
    {
        if (this.IsDisposed)
        {
            return;
        }

        if (discardQueuedDrops)
        {
            death.DiscardQueuedDrops();
        }
        death.CaptureLootDrops(this.drops, static drop => drop.destroy());
    }

    private void PopulateLevel(Hook_Level.orig_attachMobs orig, Level level)
    {
        var previous = this.placing;
        this.placing = level;
        try
        {
            orig(level);
        }
        finally
        {
            this.placing = previous;
        }
    }

    // Only attachMobs discards the result. Replication and later interactive spawns need the native Mob.
    private Mob? AttachMob(Hook_Level.orig_attachMob orig, Level level, dc.level.Mob descriptor)
        => this.placing == level && !descriptor.inShrine && !descriptor.inStone && !descriptor.inEgg
            ? null : orig(level, descriptor);
}
