namespace DeadCellsMultiplayerX.Client.World.Mobs;

using dc.en;
using dc.pr;
using DeadCellsMultiplayerX.Engine;

/// <summary>Keep native terrain checks, shrines, statues, eggs and counts during guest generation.</summary>
internal sealed class LevelMobPlacement
{
    private Level? placing;

    internal void RegisterHooks(HookGroup hooks)
    {
        hooks.Subscribe(
            () => Hook_Level.attachMobs += this.PopulateLevel,
            () => Hook_Level.attachMobs -= this.PopulateLevel);
        hooks.Subscribe(
            () => Hook_Level.attachMob += this.AttachMob,
            () => Hook_Level.attachMob -= this.AttachMob);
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
