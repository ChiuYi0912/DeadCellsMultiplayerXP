namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Items;

using dc.en.inter;
using dc.en;
using dc.tool;
using dc;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Items;

/// <summary>Replays a server-confirmed pickup through the local hero's native pickup flow.</summary>
internal sealed class LocalHeroItemDropPickup : IDisposable
{
    private readonly HookGroup hooks = new();
    private PickupReplay? activeReplay;

    private readonly record struct PickupReplay(Hero Hero, Inventory Inventory, InventItem Item, int Slot)
    {
        public bool Matches(Inventory inventory, InventItem item)
            => this.Inventory.HashlinkPointer == inventory.HashlinkPointer && this.Item.HashlinkPointer == item.HashlinkPointer;
    }

    public LocalHeroItemDropPickup()
    {
        this.hooks.Subscribe(
            () => Hook_Inventory.needPlayerDecision += this.Hook_Inventory_needPlayerDecision,
            () => Hook_Inventory.needPlayerDecision -= this.Hook_Inventory_needPlayerDecision);
        this.hooks.Subscribe(
            () => Hook_Inventory.equip += this.Hook_Inventory_equip,
            () => Hook_Inventory.equip -= this.Hook_Inventory_equip);
    }

    public bool IsReplayingPickup(Hero hero, InventItem item)
    {
        var replay = this.activeReplay;
        return replay.HasValue && replay.Value.Hero.HashlinkPointer == hero.HashlinkPointer
            && replay.Value.Item.HashlinkPointer == item.HashlinkPointer;
    }

    public bool TryReplayPickup(Hero hero, ItemDrop? drop, ItemRef snapshot, int slot)
    {
        var kind = (InventItemKind.Indexes)snapshot.Kind;
        var level = hero._level;
        var levelIsMissingOrKindMatchesRange = level == null
            || kind is not (InventItemKind.Indexes.Weapon or InventItemKind.Indexes.Active);
        if (levelIsMissingOrKindMatchesRange)
        {
            return false;
        }

        var inventory = hero.inventory;
        var count = kind == InventItemKind.Indexes.Weapon ? inventory.nbWeapons : inventory.nbActives;
        var slotAtLeastCount = (uint)slot >= (uint)count;
        if (slotAtLeastCount)
        {
            return false;
        }

        var item = ItemCodec.Create(snapshot);
        item.posID = -1;
        // Resync can deliver the receipt after the drop has gone. The native pickup only needs a source for its effects.
        var source = drop != null && ReferenceEquals(drop._level, level)
            ? drop
            : new Entity { _level = level, destroyed = true, cx = hero.cx, cy = hero.cy, xr = hero.xr, yr = hero.yr };

        var completed = false;
        var previous = this.activeReplay;
        this.activeReplay = new(hero, inventory, item, slot);
        try
        {
            hero.pickItem(source, item, ok => completed = ok);
        }
        finally
        {
            this.activeReplay = previous;
        }

        return completed;
    }

    private bool Hook_Inventory_needPlayerDecision(Hook_Inventory.orig_needPlayerDecision orig, Inventory self, InventItem item)
    {
        var pickup = this.activeReplay;
        if (!pickup.HasValue || !pickup.Value.Matches(self, item))
        {
            return orig(self, item);
        }

        // Hero.pickItem has saved its cooldowns before it asks the inventory for a decision.
        var replay = pickup.Value;
        var current = item.kind is InventItemKind.Weapon ? self.getEquippedWeaponOn(replay.Slot) : self.getActiveOn(replay.Slot);
        var hasCurrent = current != null;
        if (hasCurrent)
        {
            replay.Hero.dropAndUpdateItem(current);
        }
        orig(self, item);
        return false;
    }

    private bool Hook_Inventory_equip(Hook_Inventory.orig_equip orig, Inventory self, InventItem item)
    {
        var equipped = orig(self, item);
        var pickup = this.activeReplay;
        if (equipped && pickup.HasValue && pickup.Value.Matches(self, item))
        {
            // Vanilla chooses the first empty slot. Use the confirmed slot before the pickup updates the HUD.
            item.posID = pickup.Value.Slot;
        }
        return equipped;
    }

    public void Dispose() => this.hooks.Dispose();
}
