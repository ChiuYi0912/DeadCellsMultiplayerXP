namespace DeadCellsMultiplayerX.Server.Session.World.Heroes.Replication;

using DeadCellsMultiplayerX.Server.Session.World.Replication.Frames;

internal sealed class SpawnSynchronizer(ClientFrameCollector frames)
{
    private readonly ClientFrameCollector frames = frames;

    public void Sync(ServerHero hero)
    {
        var shouldKeepExistingEquipment = !hero.IsAlive || hero.HoldsEquipment;
        if (shouldKeepExistingEquipment)
        {
            return;
        }

        if (!this.frames.TryGetHeroSpawn(hero.OwnerGuid, out var spawn, out var appliedPickupAward))
        {
            return;
        }

        var releasedPickup = hero.Loadout.SyncLoadout(spawn.Loadout, appliedPickupAward);

        if (spawn.Loadout != null)
        {
            var didStatTiersChange = hero.Hero.brutalityTier != spawn.Loadout.BrutalityTier
                || hero.Hero.survivalTier != spawn.Loadout.SurvivalTier
                || hero.Hero.tacticTier != spawn.Loadout.TacticTier;
            if (didStatTiersChange)
            {
                hero.SetTiers(
                    spawn.Loadout.BrutalityTier,
                    spawn.Loadout.SurvivalTier,
                    spawn.Loadout.TacticTier);
            }
        }

        var shouldReuseExistingSpawn = !hero.NeedsSpawn(spawn.Version) && !releasedPickup;
        if (shouldReuseExistingSpawn)
        {
            return;
        }

        if (spawn.Loadout != null)
        {
            hero.Inventory.EquipLoadout(hero.Loadout.MergePickedUpEquipment(spawn.Loadout), syncExistingAmmo: false);
        }

        hero.MarkSpawnApplied(spawn.Version);
    }

    public void SyncAll(IEnumerable<ServerHero> heroes)
    {
        foreach (var hero in heroes)
        {
            this.Sync(hero);
        }
    }
}
