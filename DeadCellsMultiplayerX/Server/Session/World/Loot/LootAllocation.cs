namespace DeadCellsMultiplayerX.Server.Session.World.Loot;

using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Gameplay.Loot;
using DeadCellsMultiplayerX.Server.Session.World.Heroes;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Entities;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Frames;
using NativePickup = dc.en.Loot;

internal sealed class LootAllocation(ServerEntityRegistry entities, LootPickup pickup)
{
    private const long MaxHeroFrameAgeMs = 2000;
    private const long MagnetRetryMs = 250;
    private readonly List<uint> tickResources = [];
    private readonly List<ServerHero> activeHeroes = [];
    private readonly List<ServerHero> candidates = [];
    private readonly Dictionary<LootKind, int> nextRemainder = [];

    public void TickMagnets(ServerHeroRoster heroes, ClientFrameCollector frames, long nowMs)
    {
        var resourceIdsIsEmpty = pickup.ResourceIds.Count == 0;
        if (resourceIdsIsEmpty)
        {
            return;
        }

        this.activeHeroes.Clear();
        foreach (var actor in heroes.Heroes)
        {
            var hasFreshLivingHero = actor.IsAlive && frames.TryGetFreshHeroState(actor.OwnerGuid, nowMs, MaxHeroFrameAgeMs, out var state)
                && !state.IsDead && state.Life > 0 && state.Pos != null
                && actor.LevelKey.LevelId == state.LevelId && actor.LevelKey.SubLevelIndex == state.SubLevelIndex;
            if (hasFreshLivingHero)
            {
                this.activeHeroes.Add(actor);
            }
        }
        this.activeHeroes.Sort(static (first, second) => StringComparer.Ordinal.Compare(first.OwnerGuid, second.OwnerGuid));

        this.tickResources.Clear();
        this.tickResources.AddRange(pickup.ResourceIds);
        foreach (var netId in this.tickResources)
        {
            if (pickup.IsDisposed)
            {
                return;
            }
            if (!entities.TryGet(netId, out var entry) || entry.Native is not NativePickup loot
                || entry.Descriptor is not ServerLootState state)
            {
                pickup.Forget(netId);
                continue;
            }
            if (loot.destroyed)
            {
                pickup.UnregisterLoot(loot, netId, EntityDespawnReason.Removed);
                continue;
            }
            var levelIsMissing = loot._level == null;
            if (levelIsMissing)
            {
                continue;
            }
            var assignment = state.Assignment;
            if (assignment != null)
            {
                this.AdvanceMagnet(netId, loot, state, assignment, nowMs);
                continue;
            }
            var nowMsAtLeastRetryAtMs = nowMs >= state.RetryAtMs;
            if (nowMsAtLeastRetryAtMs)
            {
                this.AssignAvailableLoot(netId, loot, state, nowMs);
            }
        }
    }

    public void MarkPublishedMagnets(WorldFrame frame)
    {
        foreach (var entity in frame.Entities)
        {
            if (entity.LootMagnet is not { InFlight: true } magnet || !entities.TryGet(entity.NetId, out var entry))
            {
                continue;
            }
            var assignment = (entry.Descriptor as ServerLootState)?.Assignment;
            if (assignment != null)
            {
                var revisionMatchesExpectedRevision = assignment.Revision == magnet.Revision;
                if (revisionMatchesExpectedRevision)
                {
                    assignment.Published = true;
                }
            }
        }
    }

    private void AdvanceMagnet(uint netId, NativePickup loot, ServerLootState state,
        ServerLootMagnetAssignment assignment, long nowMs)
    {
        var target = assignment.Target;
        var level = loot._level;
        var shouldRelease = !this.activeHeroes.Contains(target) || !ReferenceEquals(assignment.Body, target.Hero)
            || !ReferenceEquals(assignment.Body._level, level) || !ReferenceEquals(loot.magnetedTo, assignment.Body);
        if (shouldRelease)
        {
            state.Release();
            state.RetryAtMs = nowMs + MagnetRetryMs;
            LootRules.ResetMagnet(loot, state.Spawn.CellScale);
            return;
        }

        var arrivedAndNowMsAtLeastRetryAtMs = assignment.Arrived && assignment.Published && nowMs >= state.RetryAtMs;
        if (arrivedAndNowMsAtLeastRetryAtMs)
        {
            var commitPickupDiffersFromNone = pickup.CommitPickup(target, loot, state.Spawn, netId, level) != HeroRejection.None;
            if (commitPickupDiffersFromNone)
            {
                state.RetryAtMs = nowMs + MagnetRetryMs;
            }
        }
    }

    private void AssignAvailableLoot(uint netId, NativePickup loot, ServerLootState state, long nowMs)
    {
        this.candidates.Clear();
        foreach (var actor in this.activeHeroes)
        {
            if (LootRules.IsInMagnetRange(loot, actor.Hero))
            {
                this.candidates.Add(actor);
            }
        }
        var count = this.candidates.Count;
        var countIsZero = count == 0;
        if (countIsZero)
        {
            return;
        }

        if (LootRules.IsDoorKey(loot))
        {
            var closest = this.candidates.MinBy(actor =>
            {
                var hero = actor.Hero;
                var dx = loot.cx + loot.xr - hero.cx - hero.xr;
                var dy = loot.cy + loot.yr - hero.cy - hero.yr;
                return (dx * dx) + (dy * dy);
            });
            AssignMagnet(loot, state, closest!);
            return;
        }

        var kind = state.Spawn.Kind;
        var firstRemainder = this.nextRemainder.GetValueOrDefault(kind) % count;
        var countMatches1OrAmountAtMost1 = count == 1 || !state.MaySplit || state.Spawn.Amount <= 1;
        if (countMatches1OrAmountAtMost1)
        {
            AssignMagnet(loot, state, this.candidates[firstRemainder]);
            var countExceeds1 = count > 1;
            if (countExceeds1)
            {
                this.nextRemainder[kind] = LootShares.AdvanceRemainder(firstRemainder, count, 1);
            }
            return;
        }

        if (this.TrySplit(netId, loot, state, firstRemainder))
        {
            this.nextRemainder[kind] = LootShares.AdvanceRemainder(firstRemainder, count, state.Spawn.Amount % count);
        }
        else
        {
            state.RetryAtMs = nowMs + MagnetRetryMs;
        }
    }

    private bool TrySplit(uint netId, NativePickup source, ServerLootState state, int firstRemainder)
    {
        var spawn = state.Spawn;
        using var claim = pickup.TryClaim(netId);
        var claimIsMissing = claim == null;
        if (claimIsMissing)
        {
            return false;
        }

        var children = new List<NativePickup>(this.candidates.Count);
        var committed = false;
        try
        {
            for (var i = 0; i < this.candidates.Count; i++)
            {
                var amount = LootShares.AmountFor(spawn.Amount, this.candidates.Count, i, firstRemainder);
                var amountIsZero = amount == 0;
                if (amountIsZero)
                {
                    continue;
                }
                var data = new LootSpawnData
                {
                    Kind = spawn.Kind,
                    Amount = amount,
                    Combo = spawn.Combo,
                    Cx = source.cx,
                    Cy = source.cy,
                    CellColor = spawn.CellColor,
                    CellScale = spawn.CellScale,
                    CellHasLight = spawn.CellHasLight,
                    CellDisableStats = spawn.CellDisableStats,
                };
                if (LootSpawns.Create(source._level, data) is not NativePickup { destroyed: false } child)
                {
                    return false;
                }
                children.Add(child);
                LootRules.CopyDropMotion(source, child);
                var childId = pickup.Register(child, data, maySplit: false);
                if (!entities.TryGet(childId, out var entry) || entry.Descriptor is not ServerLootState childState)
                {
                    return false;
                }
                AssignMagnet(child, childState, this.candidates[i]);
            }

            var cannotSplit = pickup.IsDisposed || source.destroyed || children.Any(child => child.destroyed);
            if (cannotSplit)
            {
                return false;
            }

            source.destroy();
            committed = source.destroyed;
            return committed;
        }
        finally
        {
            if (source.destroyed)
            {
                pickup.UnregisterLoot(source, netId, committed ? EntityDespawnReason.Split : EntityDespawnReason.Removed);
            }
            if (!committed)
            {
                foreach (var child in children)
                {
                    if (entities.TryGetNetId(child, out var childId))
                    {
                        pickup.UnregisterLoot(child, childId, EntityDespawnReason.Removed);
                    }
                    if (!child.destroyed)
                    {
                        child.destroy();
                    }
                }
            }
        }
    }

    private static void AssignMagnet(NativePickup loot, ServerLootState state, ServerHero target)
    {
        state.Assign(target);

        loot.allocateTo(target.Hero);
    }
}
