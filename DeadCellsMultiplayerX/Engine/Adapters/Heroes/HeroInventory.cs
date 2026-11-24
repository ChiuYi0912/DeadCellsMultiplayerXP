namespace DeadCellsMultiplayerX.Engine.Adapters.Heroes;

using dc.en;
using dc.tool;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Loadout;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Simulation.Loadout;
using HaxeProxy.Runtime;
using ModCore.Utilities;

public sealed class HeroInventory
{
    private readonly Hero hero;

    public HeroInventory(Hero hero)
    {
        ArgumentNullException.ThrowIfNull(hero);
        this.hero = hero;
    }

    public bool ApplyEquipment(PlayerLoadout loadout)
    {
        ArgumentNullException.ThrowIfNull(loadout);

        var inventory = this.hero.inventory;
        if (inventory == null || this.hero.weaponsManager == null ||
            this.hero.activeSkillsManager == null || this.hero.mainSkillsManager == null)
        {
            throw new InvalidOperationException("Hero must be initialized before applying equipment.");
        }

        if (loadout.Weapons.Count > inventory.nbWeapons || loadout.Actives.Count > inventory.nbActives)
        {
            throw new ArgumentException("Equipment exceeds the native inventory slot count.", nameof(loadout));
        }

        var weaponChanges = new (InventItem? Current, InventItem? Next, int Ammo)[inventory.nbWeapons];
        var activeChanges = new (InventItem? Current, InventItem? Next, int Ammo)[inventory.nbActives];

        for (var slot = 0; slot < weaponChanges.Length; slot++)
        {
            weaponChanges[slot] = PrepareEquipment(
                inventory.getEquippedWeaponOn(slot),
                slot < loadout.Weapons.Count ? loadout.Weapons[slot] : null,
                InventItemKind.Indexes.Weapon, slot);
        }

        for (var slot = 0; slot < activeChanges.Length; slot++)
        {
            activeChanges[slot] = PrepareEquipment(
                inventory.getActiveOn(slot),
                slot < loadout.Actives.Count ? loadout.Actives[slot] : null,
                InventItemKind.Indexes.Active, slot);
        }

        var (currentTalisman, nextTalisman, talismanAmmo) = PrepareEquipment(
            inventory.hasTalisman() ? inventory.getTalisman() : null,
            loadout.Talisman, InventItemKind.Indexes.Talisman, 0);

        var equipmentChanged = ApplySlots(inventory, weaponChanges, InventItemKind.Indexes.Weapon);
        equipmentChanged |= ApplySlots(inventory, activeChanges, InventItemKind.Indexes.Active);
        equipmentChanged |= ApplySlot(
            inventory, currentTalisman, nextTalisman, 0, InventItemKind.Indexes.Talisman);
        nextTalisman?.ammo = talismanAmmo;

        if (equipmentChanged)
        {
            this.hero.onEquipedItemsChange(Ref<bool>.In(false), default, default);
        }

        return equipmentChanged;
    }

    public bool ApplyItem(int slot, ItemRef snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var inventory = this.hero.inventory;
        var kind = (InventItemKind.Indexes)snapshot.Kind;
        var weapon = kind == InventItemKind.Indexes.Weapon;
        if (kind is not (InventItemKind.Indexes.Weapon or InventItemKind.Indexes.Active)
            || slot < 0 || slot >= (weapon ? inventory.nbWeapons : inventory.nbActives))
        {
            throw new ArgumentException("Event equipment does not match a native equipment slot.", nameof(snapshot));
        }
        var (current, next, ammo) = PrepareEquipment(weapon ? inventory.getEquippedWeaponOn(slot) : inventory.getActiveOn(slot),
            LoadoutCodec.CreateSlot(snapshot), kind, slot);
        var changed = ApplySlot(inventory, current, next, slot, kind);
        next?.ammo = ammo;
        if (changed)
        {
            this.hero.onEquipedItemsChange(Ref<bool>.In(false), default, default);
        }
        return changed;
    }

    private static (InventItem? Current, InventItem? Next, int Ammo) PrepareEquipment(
        InventItem? current,
        EquipmentSlot? equipment,
        InventItemKind.Indexes kind,
        int slot)
    {
        var snapshot = LoadoutCodec.ToItemRef(equipment, slot);
        if (snapshot == null)
        {
            return (current, null, 0);
        }

        if (snapshot.Kind != (int)kind)
        {
            throw new ArgumentException($"Item '{snapshot.ItemId}' does not match equipment category {kind}.");
        }

        if (current != null && MatchesDefinition(current, snapshot))
        {
            return (current, current, snapshot.Ammo);
        }

        if (dc.Data.Class.item.byId.get(snapshot.ItemId.AsHaxeString()) == null)
        {
            throw new ArgumentException($"Unknown equipment item '{snapshot.ItemId}'.");
        }

        var next = ItemCodec.Create(snapshot, kind);
        var group = next._itemData.group;
        var validGroup = (kind, group) switch
        {
            (InventItemKind.Indexes.Weapon, 4 or 5 or 6) => true,
            (InventItemKind.Indexes.Active, 0 or 1 or 2 or 3) => true,
            (InventItemKind.Indexes.Talisman, 7) => true,
            _ => false,
        };

        if (!validGroup)
        {
            throw new ArgumentException($"Item '{snapshot.ItemId}' cannot be equipped as {kind}.");
        }

        return (current, next, snapshot.Ammo);
    }

    private static bool ApplySlots(
        Inventory inventory,
        (InventItem? Current, InventItem? Next, int Ammo)[] changes,
        InventItemKind.Indexes kind)
    {
        var equipmentChanged = false;
        for (var slot = 0; slot < changes.Length; slot++)
        {
            var (current, next, ammo) = changes[slot];
            equipmentChanged |= ApplySlot(inventory, current, next, slot, kind);
            next?.ammo = ammo;
        }

        return equipmentChanged;
    }

    private static bool ApplySlot(
        Inventory inventory,
        InventItem? current,
        InventItem? next,
        int slot,
        InventItemKind.Indexes kind)
    {
        if (ReferenceEquals(current, next))
        {
            return false;
        }

        if (next == null)
        {
            inventory.remove(current);
            return true;
        }

        if (current != null)
        {
            inventory.replace(current, next);
            return true;
        }

        _ = inventory.add(next);
        if (next.posID != slot && kind == InventItemKind.Indexes.Weapon)
        {
            inventory.swapWeapons();
        }
        else if (next.posID != slot && kind == InventItemKind.Indexes.Active)
        {
            inventory.swapSkills();
        }

        return true;
    }

    private static bool MatchesDefinition(InventItem item, ItemRef snapshot)
    {
        var current = ItemCodec.Collect(item);
        if ((current.Kind != snapshot.Kind) ||
            (current.ItemId != snapshot.ItemId) ||
            (current.ItemLevel != Math.Max(1, snapshot.ItemLevel)))
        {
            return false;
        }

        if ((snapshot.PermanentId != 0) && (current.PermanentId != snapshot.PermanentId))
        {
            return false;
        }

        return current.Affixes.SequenceEqual(snapshot.Affixes.Where(affix => !string.IsNullOrEmpty(affix))) &&
            current.InactiveAffixes.SequenceEqual(snapshot.InactiveAffixes.Where(affix => !string.IsNullOrEmpty(affix)));
    }
}
