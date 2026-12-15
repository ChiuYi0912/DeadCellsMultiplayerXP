namespace DeadCellsMultiplayerX.Server.Session.World.Loot;

using dc;
using dc.en;
using dc.en.loot;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Heroes;
using DeadCellsMultiplayerX.Gameplay.Loot;
using DeadCellsMultiplayerX.Server.Session.Native.Levels;
using DeadCellsMultiplayerX.Server.Session.World.Heroes;
using DeadCellsMultiplayerX.Server.Session.World.Replication;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Entities;
using NativePickup = dc.en.Loot;

internal sealed class LootPickup : IDisposable
{
    private readonly ServerEntityRegistry entities;
    private readonly ServerDoorKeys doorKeys;
    private readonly HookGroup hooks = new();
    private readonly HashSet<uint> claiming = [];
    private readonly PickupAwardLedger<LootPickedUpData> awards = new();
    private readonly SortedSet<uint> resourceIds = [];
    internal IReadOnlyCollection<uint> ResourceIds => this.resourceIds;
    internal void Forget(uint netId) => this.resourceIds.Remove(netId);
    internal bool IsDisposed { get; private set; }

    private NativePickup? probingPickup;
    private (NativePickup Loot, Hero Hero)? committingNativePickup;

    internal HeroRejection CommitPickup(ServerHero actor, NativePickup loot, LootSpawnData data, uint netId, Level level)
    {
        using var claim = this.awards.CanRecord(actor.OwnerGuid) ? this.TryClaim(netId) : null;
        var claimIsMissing = claim == null;
        if (claimIsMissing)
        {
            return HeroRejection.NotReady;
        }
        var game = level.game;
        var hero = actor.Hero;
        using var heroContext = HeroContextScope.Enter(game, hero);
        var reward = new LootPickedUpData { NetId = netId };
        this.CollectNativeReward(game, hero, loot, data, reward);

        if (this.IsDisposed)
        {
            return HeroRejection.NotReady;
        }
        if (reward.KeyId != null)
        {
            var keyDeltaIsPositive = reward.KeyDelta > 0;
            if (keyDeltaIsPositive)
            {
                this.doorKeys.Grant(actor.OwnerGuid, reward.KeyId, reward.KeyDelta);
            }
        }
        this.awards.Record(actor.OwnerGuid, reward);
        this.UnregisterLoot(loot, netId, EntityDespawnReason.PickedUp);
        if (!loot.destroyed)
        {
            loot.destroy();
        }
        return HeroRejection.None;
    }

    private void CollectNativeReward(Game game, Hero hero, NativePickup loot, LootSpawnData data, LootPickedUpData reward)
    {
        var beforeGold = game.data.money;
        var beforeCells = hero.cells;
        var key = LootRules.IsDoorKey(loot) && loot is PreciousItem precious ? precious.item.getItemKind() : null;
        var beforeKeys = key == null ? 0 : hero.inventory.countItemKind(key);
        var lootNow = loot is GenericCell;
        if (lootNow)
        {
            loot.magnetedTo = hero;
        }

        this.committingNativePickup = (loot, hero);
        loot.pickUp(hero);

        reward.Gold = game.data.money - beforeGold;
        reward.Cells = hero.cells - beforeCells;
        reward.ComboGold = data.Combo ? data.Amount : 0;
        if (key != null)
        {
            reward.KeyId = key.ToString();
            reward.KeyDelta = hero.inventory.countItemKind(key) - beforeKeys;
        }
    }

    internal PickupClaim? TryClaim(uint netId)
        => !this.IsDisposed && this.claiming.Add(netId) ? new PickupClaim(this, netId) : null;

    internal readonly struct PickupClaim(LootPickup owner, uint netId) : IDisposable
    {
        private readonly (NativePickup Loot, Hero Hero)? previousPickup = owner.committingNativePickup;

        public void Dispose()
        {
            owner.committingNativePickup = this.previousPickup;
            owner.claiming.Remove(netId);
        }
    }

    public List<PickupAward<LootPickedUpData>> CollectPendingAwards() => this.awards.Collect();

    public void RegisterDoorKey(PreciousItem item)
    {
        if (!this.IsDisposed && !this.entities.TryGetNetId(item, out _) && LootRules.IsDoorKey(item)
            && LootSpawns.Describe(item) is { } data)
        {
            this.Register(item, data);
        }
    }

    public void AcknowledgeAwards(string player, long appliedAward)
        => this.awards.Acknowledge(player, appliedAward);

    internal uint Register(Entity entity, LootSpawnData data, bool maySplit = true)
    {
        if (this.entities.TryGetNetId(entity, out var existing))
        {
            return existing;
        }
        var isResource = LootRules.IsResource(entity);
        if (isResource)
        {
            LootRules.DisableEntityPickup(entity);
            if (entity is NativePickup loot)
            {
                var hasMagnetedToOrMagneting = loot.magnetedTo != null || loot.magneting;
                if (hasMagnetedToOrMagneting)
                {
                    LootRules.ResetMagnet(loot, data.CellScale);
                }
            }
        }
        var netId = this.entities.Register(EntityKind.Loot, entity, new ServerLootState(data, maySplit), entity._level);
        if (isResource)
        {
            this.resourceIds.Add(netId);
        }
        return netId;
    }

    private void Hook_Entity_destroy(Hook_Entity.orig_destroy orig, Entity self)
    {
        orig(self);
        if (self.destroyed)
        {
            var tryGetNetIdAndKindMatchesLoot = this.entities.TryGetNetId(self, out var netId)
            && !this.claiming.Contains(netId) && this.entities.TryGet(netId, out var entry) && entry.Kind == EntityKind.Loot;
            if (tryGetNetIdAndKindMatchesLoot)
            {
                this.UnregisterLoot(self, netId, EntityDespawnReason.Removed);
            }
        }
    }

    internal void UnregisterLoot(Entity entity, uint netId, EntityDespawnReason reason)
    {
        this.entities.Remove(entity, reason);
        this.resourceIds.Remove(netId);
    }

    private ServerLootState? FindLootState(NativePickup loot)
        => this.entities.TryGetNetId(loot, out var netId) && this.entities.TryGet(netId, out var entry) && LootRules.IsResource(loot)
            ? entry.Descriptor as ServerLootState
            : null;

    internal LootPickup(ServerEntityRegistry entities, ServerDoorKeys doorKeys)
    {
        this.entities = entities;
        this.doorKeys = doorKeys;
        this.hooks.Subscribe(
            () => Hook_Entity.destroy += this.Hook_Entity_destroy,
            () => Hook_Entity.destroy -= this.Hook_Entity_destroy);
        this.hooks.Subscribe(
            () => Hook_Loot.canBePickedUpBy += this.Hook_Loot_canBePickedUpBy,
            () => Hook_Loot.canBePickedUpBy -= this.Hook_Loot_canBePickedUpBy
        );
        this.hooks.Subscribe(
            () => Hook_Loot.pickMagnetTarget += this.Hook_Loot_pickMagnetTarget,
            () => Hook_Loot.pickMagnetTarget -= this.Hook_Loot_pickMagnetTarget
        );
        this.hooks.Subscribe(
            () => Hook_Loot.allocateTo += this.Hook_Loot_allocateTo,
            () => Hook_Loot.allocateTo -= this.Hook_Loot_allocateTo
        );
        this.hooks.Subscribe(
            () => Hook_Loot.startMagnet += this.Hook_Loot_startMagnet,
            () => Hook_Loot.startMagnet -= this.Hook_Loot_startMagnet
        );
        this.hooks.Subscribe(
            () => Hook_Loot.pickUpdate += this.Hook_Loot_pickUpdate,
            () => Hook_Loot.pickUpdate -= this.Hook_Loot_pickUpdate
        );
        this.hooks.Subscribe(
            () => Hook_GenericCell.pickUp += this.Hook_GenericCell_pickUp,
            () => Hook_GenericCell.pickUp -= this.Hook_GenericCell_pickUp
        );
        this.hooks.Subscribe(
            () => Hook_PreciousItem.pickUp += this.Hook_PreciousItem_pickUp,
            () => Hook_PreciousItem.pickUp -= this.Hook_PreciousItem_pickUp
        );
    }

    private bool Hook_Loot_canBePickedUpBy(Hook_Loot.orig_canBePickedUpBy orig, NativePickup self, Entity other)
    {
        var state = this.FindLootState(self);
        if (state == null)
        {
            return orig(self, other);
        }
        var assignment = state.Assignment;
        if (assignment == null || !ReferenceEquals(assignment.Body, other))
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
        var findLootStateIsMissing = this.FindLootState(self) == null;
        if (findLootStateIsMissing)
        {
            orig(self);
        }
    }

    private void Hook_Loot_allocateTo(Hook_Loot.orig_allocateTo orig, NativePickup self, Entity target)
    {
        var state = this.FindLootState(self);
        var stateIsMissingOrAssignmentBodyMatchesTarget = state == null || ReferenceEquals(state.Assignment?.Body, target);
        if (stateIsMissingOrAssignmentBodyMatchesTarget)
        {
            orig(self, target);
        }
    }

    private void Hook_Loot_startMagnet(Hook_Loot.orig_startMagnet orig, NativePickup self, Entity target)
    {
        var state = this.FindLootState(self);
        var assignment = state?.Assignment;
        var stateIsMissingOrAssignment = state == null
            || (assignment != null && ReferenceEquals(assignment.Body, target)
                && !self.magneting && !LootRules.IsDropLocked(self));
        if (stateIsMissingOrAssignment)
        {
            orig(self, target);
        }
    }

    private void Hook_Loot_pickUpdate(Hook_Loot.orig_pickUpdate orig, NativePickup self)
    {
        var state = this.FindLootState(self);
        if (state == null)
        {
            orig(self);
            return;
        }
        var cannotHook_Loot_pickUpdate = self is GenericCell || !self.magneting || state.Assignment is not { Arrived: false };
        if (cannotHook_Loot_pickUpdate)
        {
            return;
        }
        var previous = this.probingPickup;
        this.probingPickup = self;
        try
        {
            orig(self);
        }
        finally
        {
            this.probingPickup = previous;
        }
    }

    private void Hook_GenericCell_pickUp(Hook_GenericCell.orig_pickUp orig, GenericCell self, Hero hero)
    {
        if (this.AcceptNativePickup(self, hero))
        {
            orig(self, hero);
        }
    }

    private void Hook_PreciousItem_pickUp(Hook_PreciousItem.orig_pickUp orig, PreciousItem self, Hero hero)
    {
        this.RegisterDoorKey(self);
        if (this.AcceptNativePickup(self, hero))
        {
            orig(self, hero);
        }
    }

    private bool AcceptNativePickup(NativePickup loot, Hero hero)
    {
        var state = this.FindLootState(loot);
        var commit = this.committingNativePickup;
        if (state == null)
        {
            return true;
        }

        var hasValueAndHeroMatchesHero = commit.HasValue && ReferenceEquals(commit.Value.Loot, loot) && ReferenceEquals(commit.Value.Hero, hero);
        if (hasValueAndHeroMatchesHero)
        {
            return true;
        }
        var assignment = state.Assignment;
        if (assignment != null && ReferenceEquals(assignment.Body, hero))
        {
            assignment.Arrived = true;
        }
        return false;
    }

    public void Dispose()
    {
        this.IsDisposed = true;
        this.hooks.Dispose();
        this.claiming.Clear();
        this.resourceIds.Clear();
        this.awards.Clear();
    }
}
