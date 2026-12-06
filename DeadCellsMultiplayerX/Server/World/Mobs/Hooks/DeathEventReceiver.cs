namespace DeadCellsMultiplayerX.Server.World.Mobs.Hooks;

using dc.en;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Death;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Server.World.Mobs.Behavior;
using DeadCellsMultiplayerX.Server.World.Mobs.Combat;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;

internal sealed class DeathEventReceiver(
    ServerMobModifierRegistry modifiers,
    ServerEntityRegistry entities,
    ServerAggroManager aggro,
    Func<long> clock) : ScopedEventReceiver, IOnMobDying, IOnMobDied
{
    void IOnMobDying.OnMobDying(MobDeathContext death)
    {
        if (this.IsDisposed)
        {
            return;
        }

        var mob = death.Mob;
        modifiers.DispatchMobDied(mob, clock());
        if (!this.IsDisposed)
        {
            death.UseHeroContext(aggro.ResolveMobHeroContext(mob));
            if (entities.AreMobDropsSuppressed(mob))
            {
                death.DiscardQueuedDrops();
            }
            else
            {
                death.SpawnQueuedDrops();
            }
        }
    }

    void IOnMobDied.OnMobDied(Mob mob)
    {
        if (!this.IsDisposed)
        {
            entities.MarkDead(mob);
        }
    }
}
