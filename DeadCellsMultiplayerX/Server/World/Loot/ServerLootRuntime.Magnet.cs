namespace DeadCellsMultiplayerX.Server.World.Loot;

using dc;
using dc.en;
using dc.en.loot;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Loot;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using DeadCellsMultiplayerX.Server.World.Replication.Frames;
using NativePickup = dc.en.Loot;

internal sealed partial class ServerLootRuntime
{
    private const long MaxHeroFrameAgeMs = 2000;
    private const long MagnetRetryMs = 250;
    private readonly SortedSet<uint> resourceIds = [];
    private readonly List<uint> tickResources = [];
    private readonly List<ServerHero> activeHeroes = [];
    private readonly List<ServerHero> candidates = [];
    private readonly Dictionary<LootKind, int> nextRemainder = [];
    private NativePickup? probingPickup;
    private (NativePickup Loot, Hero Hero)? committingNativePickup;

    public void TickMagnets(ServerHeroManager heroes, ClientFrameCollector frames, long nowMs)
    {
        if (this.resourceIds.Count == 0)
        {
            return;
        }

        this.activeHeroes.Clear();
        foreach (var actor in heroes.Heroes)
        {
            if (actor.IsAlive && frames.TryGetFreshHeroState(actor.OwnerGuid, nowMs, MaxHeroFrameAgeMs, out var state)
                && !state.IsDead && state.Life > 0 && state.Pos != null
                && actor.LevelKey.LevelId == state.LevelId && actor.LevelKey.SubLevelIndex == state.SubLevelIndex)
            {
                this.activeHeroes.Add(actor);
            }
        }
        this.activeHeroes.Sort(static (first, second) => StringComparer.Ordinal.Compare(first.OwnerGuid, second.OwnerGuid));

        this.tickResources.Clear();
        this.tickResources.AddRange(this.resourceIds);
        foreach (var netId in this.tickResources)
        {
            if (this.disposed)
            {
                return;
            }
            if (!this.entities.TryGet(netId, out var entry) || entry.Native is not NativePickup loot
                || entry.Descriptor is not ServerLootState state)
            {
                this.resourceIds.Remove(netId);
                continue;
            }
            if (loot.destroyed)
            {
                this.UnregisterLoot(loot, netId, EntityDespawnReason.Removed);
                continue;
            }
            if (loot._level == null)
            {
                continue;
            }
            if (state.Assignment is { } assignment)
            {
                this.AdvanceMagnet(netId, loot, state, assignment, nowMs);
                continue;
            }
            if (nowMs >= state.RetryAtMs)
            {
                this.AssignAvailableLoot(netId, loot, state, nowMs);
            }
        }
    }

    public void MarkPublishedMagnets(WorldFrame frame)
    {
        foreach (var entity in frame.Entities)
        {
            if (entity.LootMagnet is { InFlight: true } magnet && this.entities.TryGet(entity.NetId, out var entry)
                && entry.Descriptor is ServerLootState { Assignment: { } assignment }
                && assignment.Revision == magnet.Revision)
            {
                assignment.Published = true;
            }
        }
    }

    private void AdvanceMagnet(uint netId, NativePickup loot, ServerLootState state,
        ServerLootMagnetAssignment assignment, long nowMs)
    {
        var target = assignment.Target;
        var level = loot._level;
        if (!this.activeHeroes.Contains(target) || !ReferenceEquals(assignment.Body, target.Hero)
            || !ReferenceEquals(assignment.Body._level, level) || !ReferenceEquals(loot.magnetedTo, assignment.Body))
        {
            state.Release();
            state.RetryAtMs = nowMs + MagnetRetryMs;
            NativeLoot.ResetMagnet(loot, state.Spawn.CellScale);
            return;
        }

        if (assignment.Arrived && assignment.Published && nowMs >= state.RetryAtMs)
        {
            try
            {
                if (this.CommitPickup(target, loot, state.Spawn, netId, level) != HeroRejection.None)
                {
                    state.RetryAtMs = nowMs + MagnetRetryMs;
                }
            }
            catch (Exception ex)
            {
                state.RetryAtMs = nowMs + MagnetRetryMs;
                Logger.Error(ex, "Authoritative loot pickup failed: loot={NetId} player={Player}", netId, target.OwnerGuid);
            }
        }
    }

    private void AssignAvailableLoot(uint netId, NativePickup loot, ServerLootState state, long nowMs)
    {
        this.candidates.Clear();
        foreach (var actor in this.activeHeroes)
        {
            if (NativeLoot.IsInMagnetRange(loot, actor.Hero))
            {
                this.candidates.Add(actor);
            }
        }
        var count = this.candidates.Count;
        if (count == 0)
        {
            return;
        }

        var kind = state.Spawn.Kind;
        var firstRemainder = this.nextRemainder.GetValueOrDefault(kind) % count;
        if (count == 1 || !state.MaySplit || state.Spawn.Amount <= 1)
        {
            AssignMagnet(loot, state, this.candidates[firstRemainder]);
            if (count > 1)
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
        var children = new List<(NativePickup Loot, uint NetId)>();
        var prepared = false;
        this.claiming.Add(netId);
        try
        {
            for (var i = 0; i < this.candidates.Count; i++)
            {
                var amount = LootShares.AmountFor(spawn.Amount, this.candidates.Count, i, firstRemainder);
                if (amount == 0)
                {
                    continue;
                }
                var data = new LootSpawnData
                {
                    Kind = spawn.Kind, Amount = amount, Combo = spawn.Combo, Cx = source.cx, Cy = source.cy,
                    CellColor = spawn.CellColor, CellScale = spawn.CellScale, CellHasLight = spawn.CellHasLight,
                    CellDisableStats = spawn.CellDisableStats,
                };
                if (NativeLoot.Create(source._level, data) is not NativePickup { destroyed: false } child)
                {
                    return false;
                }
                children.Add((child, 0));
                NativeLoot.CopyDropMotion(source, child);
                var childId = this.Register(child, data, maySplit: false);
                children[^1] = (child, childId);
                if (!this.entities.TryGet(childId, out var entry) || entry.Descriptor is not ServerLootState childState)
                {
                    return false;
                }
                AssignMagnet(child, childState, this.candidates[i]);
            }

            prepared = true;
            source.destroy();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Shared loot split failed: loot={NetId}", netId);
        }
        finally
        {
            this.claiming.Remove(netId);
            if (prepared && source.destroyed)
            {
                this.UnregisterLoot(source, netId, EntityDespawnReason.Split);
            }
            else
            {
                foreach (var (child, childId) in children)
                {
                    try
                    {
                        child.destroy();
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(ex, "Shared loot split rollback failed: loot={NetId}", childId);
                    }
                    this.UnregisterLoot(child, childId, EntityDespawnReason.Removed);
                }
            }
        }
        return prepared && source.destroyed;
    }

    private static void AssignMagnet(NativePickup loot, ServerLootState state, ServerHero target)
    {
        state.Assign(target);
        // The native fixed update starts the flight when the original drop lock expires.
        loot.allocateTo(target.Hero);
    }

    private void UnregisterLoot(Entity entity, uint netId, EntityDespawnReason reason)
    {
        this.entities.Remove(entity, reason);
        this.resourceIds.Remove(netId);
    }

    private ServerLootState? FindLootState(NativePickup loot)
        => this.entities.TryGetNetId(loot, out var netId) && this.entities.TryGet(netId, out var entry)
            ? entry.Descriptor as ServerLootState
            : null;

    private void RegisterMagnetHooks()
    {
        this.hooks.Subscribe(() => Hook_Loot.canBePickedUpBy += this.Hook_Loot_canBePickedUpBy,
            () => Hook_Loot.canBePickedUpBy -= this.Hook_Loot_canBePickedUpBy);
        this.hooks.Subscribe(() => Hook_Loot.pickMagnetTarget += this.Hook_Loot_pickMagnetTarget,
            () => Hook_Loot.pickMagnetTarget -= this.Hook_Loot_pickMagnetTarget);
        this.hooks.Subscribe(() => Hook_Loot.allocateTo += this.Hook_Loot_allocateTo,
            () => Hook_Loot.allocateTo -= this.Hook_Loot_allocateTo);
        this.hooks.Subscribe(() => Hook_Loot.startMagnet += this.Hook_Loot_startMagnet,
            () => Hook_Loot.startMagnet -= this.Hook_Loot_startMagnet);
        this.hooks.Subscribe(() => Hook_Loot.pickUpdate += this.Hook_Loot_pickUpdate,
            () => Hook_Loot.pickUpdate -= this.Hook_Loot_pickUpdate);
        this.hooks.Subscribe(() => Hook_GenericCell.pickUp += this.Hook_GenericCell_pickUp,
            () => Hook_GenericCell.pickUp -= this.Hook_GenericCell_pickUp);
    }

    private bool Hook_Loot_canBePickedUpBy(Hook_Loot.orig_canBePickedUpBy orig, NativePickup self, Entity other)
    {
        if (this.FindLootState(self) is not { } state)
        {
            return orig(self, other);
        }
        if (state.Assignment is not { } assignment || !ReferenceEquals(assignment.Body, other))
        {
            return false;
        }
        var eligible = orig(self, other);
        if (!ReferenceEquals(this.probingPickup, self))
        {
            return eligible;
        }
        assignment.Arrived |= eligible;
        return false;
    }

    private void Hook_Loot_pickMagnetTarget(Hook_Loot.orig_pickMagnetTarget orig, NativePickup self)
    {
        if (this.FindLootState(self) == null)
        {
            orig(self);
        }
    }

    private void Hook_Loot_allocateTo(Hook_Loot.orig_allocateTo orig, NativePickup self, Entity target)
    {
        if (this.FindLootState(self) is not { } state || ReferenceEquals(state.Assignment?.Body, target))
        {
            orig(self, target);
        }
    }

    private void Hook_Loot_startMagnet(Hook_Loot.orig_startMagnet orig, NativePickup self, Entity target)
    {
        if (this.FindLootState(self) is not { } state
            || state.Assignment is { } assignment && ReferenceEquals(assignment.Body, target)
                && !self.magneting && !NativeLoot.IsDropLocked(self))
        {
            orig(self, target);
        }
    }

    private void Hook_Loot_pickUpdate(Hook_Loot.orig_pickUpdate orig, NativePickup self)
    {
        if (this.FindLootState(self) is not { } state)
        {
            orig(self);
            return;
        }
        if (self is GenericCell || !self.magneting || state.Assignment is not { Arrived: false })
        {
            return;
        }
        var previous = this.probingPickup;
        this.probingPickup = self;
        try
        {
            // The native distance/terrain check reaches canBePickedUpBy before granting anything.
            orig(self);
        }
        finally
        {
            this.probingPickup = previous;
        }
    }

    private void Hook_GenericCell_pickUp(Hook_GenericCell.orig_pickUp orig, GenericCell self, Hero hero)
    {
        if (this.FindLootState(self) is not { } state
            || this.committingNativePickup is { } commit && ReferenceEquals(commit.Loot, self) && ReferenceEquals(commit.Hero, hero))
        {
            orig(self, hero);
        }
        else if (state.Assignment is { } assignment && ReferenceEquals(assignment.Body, hero))
        {
            assignment.Arrived = true;
        }
    }
}
