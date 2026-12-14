namespace DeadCellsMultiplayerX.Gameplay.Heroes;

using dc.en;
using dc.tool;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Loadout;
using DeadCellsMultiplayerX.Gameplay.Items;
using DeadCellsMultiplayerX.Simulation.Loadout;
using HaxeProxy.Runtime;

public sealed class HeroInventory(Hero hero)
{
    private readonly Hero hero = hero;

    private readonly record struct SlotChange(InventItem? Current, InventItem? Next, int Ammo);

    public bool EquipLoadout(PlayerLoadout loadout, bool syncExistingAmmo = true)
    {
        var inventory = this.hero.inventory;

        var weaponChanges = PrepareSlots(
            inventory.nbWeapons,
            slot => inventory.getEquippedWeaponOn(slot),
            loadout.Weapons,
            InventItemKind.Indexes.Weapon);

        var activeChanges = PrepareSlots(
            inventory.nbActives,
            slot => inventory.getActiveOn(slot),
            loadout.Actives,
            InventItemKind.Indexes.Active);

        var talismanChange = PrepareSlotChange(
            inventory.hasTalisman() ? inventory.getTalisman() : null,
            loadout.Talisman,
            InventItemKind.Indexes.Talisman,
            slot: 0);

        var equipmentChanged =
            CommitSlotChanges(inventory, weaponChanges, InventItemKind.Indexes.Weapon, syncExistingAmmo)
            | CommitSlotChanges(inventory, activeChanges, InventItemKind.Indexes.Active)
            | CommitSlotChange(inventory, talismanChange, 0, InventItemKind.Indexes.Talisman);

        if (equipmentChanged)
        {
            this.NotifyEquipmentChanged();
        }

        return equipmentChanged;
    }

    public bool EquipItem(int slot, ItemRef snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var inventory = this.hero.inventory;
        var kind = (InventItemKind.Indexes)snapshot.Kind;

        var kindMatchesRange = kind is not (InventItemKind.Indexes.Weapon or InventItemKind.Indexes.Active);
        if (kindMatchesRange)
        {
            throw new ArgumentException("Event equipment does not match a native equipment slot.", nameof(snapshot));
        }

        var isWeapon = kind == InventItemKind.Indexes.Weapon;
        var slotCount = isWeapon ? inventory.nbWeapons : inventory.nbActives;
        var slotIsNegativeOrSlotAtLeastSlotCount = slot < 0 || slot >= slotCount;
        if (slotIsNegativeOrSlotAtLeastSlotCount)
        {
            throw new ArgumentException("Event equipment does not match a native equipment slot.", nameof(snapshot));
        }

        var current = isWeapon ? inventory.getEquippedWeaponOn(slot) : inventory.getActiveOn(slot);
        var change = PrepareSlotChange(current, LoadoutCodec.CreateSlot(snapshot), kind, slot);
        var changed = CommitSlotChange(inventory, change, slot, kind);

        if (changed)
        {
            this.NotifyEquipmentChanged();
        }

        return changed;
    }

    private static SlotChange[] PrepareSlots(
    int count,
    Func<int, InventItem?> getCurrent,
    List<EquipmentSlot> equipment,
    InventItemKind.Indexes kind)
    {
        var changes = new SlotChange[count];
        for (var slot = 0; slot < count; slot++)
        {
            var next = slot < equipment.Count ? equipment[slot] : null;
            changes[slot] = PrepareSlotChange(getCurrent(slot), next, kind, slot);
        }

        return changes;
    }

    private static SlotChange PrepareSlotChange(
        InventItem? current,
        EquipmentSlot? equipment,
        InventItemKind.Indexes kind,
        int slot)
    {
        var snapshot = LoadoutCodec.ToItemRef(equipment, slot);
        if (snapshot == null)
        {
            return new SlotChange(current, null, 0);
        }

        var kindDiffersFromExpectedKind = snapshot.Kind != (int)kind;
        if (kindDiffersFromExpectedKind)
        {
            throw new ArgumentException($"Item '{snapshot.ItemId}' does not match equipment category {kind}.");
        }

        var hasCurrentAndMatchesDefinition = current != null && MatchesDefinition(current, snapshot);
        if (hasCurrentAndMatchesDefinition)
        {
            return new SlotChange(current, current, snapshot.Ammo);
        }

        var next = ItemCodec.Create(snapshot, kind);
        if (!IsValidEquipmentGroup(kind, next._itemData.group))
        {
            throw new ArgumentException($"Item '{snapshot.ItemId}' cannot be equipped as {kind}.");
        }

        return new SlotChange(current, next, snapshot.Ammo);
    }

    private static bool IsValidEquipmentGroup(InventItemKind.Indexes kind, int group) => (kind, group) switch
    {
        (InventItemKind.Indexes.Weapon, 4 or 5 or 6) => true,
        (InventItemKind.Indexes.Active, 0 or 1 or 2 or 3) => true,
        (InventItemKind.Indexes.Talisman, 7) => true,
        _ => false,
    };

    private static bool CommitSlotChanges(
        Inventory inventory,
        SlotChange[] changes,
        InventItemKind.Indexes kind,
        bool syncExistingAmmo = true)
    {
        var equipmentChanged = false;
        for (var slot = 0; slot < changes.Length; slot++)
        {
            equipmentChanged |= CommitSlotChange(inventory, changes[slot], slot, kind, syncExistingAmmo);
        }

        return equipmentChanged;
    }

    private static bool CommitSlotChange(
        Inventory inventory,
        SlotChange change,
        int slot,
        InventItemKind.Indexes kind,
        bool syncExistingAmmo = true)
    {
        var (current, next, ammo) = change;

        if (ReferenceEquals(current, next))
        {
            if (syncExistingAmmo)
            {
                next?.ammo = ammo;
            }
            return false;
        }

        if (next == null)
        {
            inventory.remove(current);
            return true;
        }

        next.ammo = ammo;
        var hasCurrentNow = current != null;
        if (hasCurrentNow)
        {
            inventory.replace(current, next);
            return true;
        }

        _ = inventory.add(next);
        var posIDDiffersFromSlotAndKindMatchesWeapon = next.posID != slot && kind == InventItemKind.Indexes.Weapon;
        if (posIDDiffersFromSlotAndKindMatchesWeapon)
        {
            inventory.swapWeapons();
        }
        else
        {
            var posIDDiffersFromSlotAndKindMatchesActive = next.posID != slot && kind == InventItemKind.Indexes.Active;
            if (posIDDiffersFromSlotAndKindMatchesActive)
            {
                inventory.swapSkills();
            }
        }

        return true;
    }

    private void NotifyEquipmentChanged() => this.hero.onEquipedItemsChange(Ref<bool>.In(false), default, default);

    private static bool MatchesDefinition(InventItem item, ItemRef snapshot)
    {
        var current = ItemCodec.Collect(item);
        var cannotMatchesDefinition = (current.Kind != snapshot.Kind) ||
            (current.ItemId != snapshot.ItemId) ||
            (current.ItemLevel != Math.Max(1, snapshot.ItemLevel));
        if (cannotMatchesDefinition)
        {
            return false;
        }

        var isDifferentPermanentItem = (snapshot.PermanentId != 0) && (current.PermanentId != snapshot.PermanentId);
        if (isDifferentPermanentItem)
        {
            return false;
        }

        return current.Affixes.SequenceEqual(snapshot.Affixes.Where(affix => !string.IsNullOrEmpty(affix))) &&
            current.InactiveAffixes.SequenceEqual(snapshot.InactiveAffixes.Where(affix => !string.IsNullOrEmpty(affix)));
    }
}
