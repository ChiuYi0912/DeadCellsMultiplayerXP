namespace DeadCellsMultiplayerX.Server.World.Mobs;

using dc.en;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using DeadCellsMultiplayerX.Server.World.Mobs.Combat;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;

internal sealed class ServerMobDeath(
    ServerEntityRegistry entities,
    MobTargeting aggro) : ScopedEventReceiver, IOnMobDying, IOnMobDied
{
    void IOnMobDying.OnMobDying(MobDeathContext death)
    {
        if (this.IsDisposed)
        {
            return;
        }

        var mob = death.Mob;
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

    void IOnMobDied.OnMobDied(Mob mob)
    {
        if (!this.IsDisposed)
        {
            entities.MarkDead(mob);
        }
    }
}
