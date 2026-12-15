namespace DeadCellsMultiplayerX.Gameplay.Heroes;

using Math = System.Math;
using dc;
using dc.en;
using dc.tool.hero;
using DeadCellsMultiplayerX.Engine;
using ModCore.Utilities;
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

    internal static void ObserveReplicas(HookGroup hooks, Func<Hero, bool> isReplica)
    {
        hooks.Subscribe(() => Hook_HeroWeaponsManager.updateWeapons += Hook_HeroWeaponsManager_updateWeapons,
            () => Hook_HeroWeaponsManager.updateWeapons -= Hook_HeroWeaponsManager_updateWeapons);
        hooks.Subscribe(() => Hook_HeroActiveSkillsManager.updateSkills += Hook_HeroActiveSkillsManager_updateSkills,
            () => Hook_HeroActiveSkillsManager.updateSkills -= Hook_HeroActiveSkillsManager_updateSkills);
        hooks.Subscribe(() => Hook_HeroActiveSkillsManager.onEquippedItemsUpdated += Hook_HeroActiveSkillsManager_onEquippedItemsUpdated,
            () => Hook_HeroActiveSkillsManager.onEquippedItemsUpdated -= Hook_HeroActiveSkillsManager_onEquippedItemsUpdated);
        hooks.Subscribe(() => Hook_HeroWeaponsManager.applyHudLockFade += Hook_HeroWeaponsManager_applyHudLockFade,
            () => Hook_HeroWeaponsManager.applyHudLockFade -= Hook_HeroWeaponsManager_applyHudLockFade);
        hooks.Subscribe(() => Hook_HeroActiveSkillsManager.hudGetSkillPower += Hook_HeroActiveSkillsManager_hudGetSkillPower,
            () => Hook_HeroActiveSkillsManager.hudGetSkillPower -= Hook_HeroActiveSkillsManager_hudGetSkillPower);
        hooks.Subscribe(() => Hook_Weapon.get_hudSkill += Hook_Weapon_get_hudSkill,
            () => Hook_Weapon.get_hudSkill -= Hook_Weapon_get_hudSkill);
        hooks.Subscribe(() => Hook_Hero.onEquipedItemsChange += Hook_Hero_onEquipedItemsChange,
            () => Hook_Hero.onEquipedItemsChange -= Hook_Hero_onEquipedItemsChange);

        void Hook_HeroWeaponsManager_updateWeapons(Hook_HeroWeaponsManager.orig_updateWeapons orig, HeroWeaponsManager self)
        {
            if (!isReplica(self.hero))
            {
                orig(self);
            }
        }

        void Hook_HeroActiveSkillsManager_updateSkills(Hook_HeroActiveSkillsManager.orig_updateSkills orig,
            HeroActiveSkillsManager self)
        {
            if (!isReplica(self.hero))
            {
                orig(self);
            }
        }

        void Hook_HeroWeaponsManager_applyHudLockFade(Hook_HeroWeaponsManager.orig_applyHudLockFade orig,
            HeroWeaponsManager self)
        {
            if (!isReplica(self.hero))
            {
                orig(self);
            }
        }

        void Hook_HeroActiveSkillsManager_onEquippedItemsUpdated(
            Hook_HeroActiveSkillsManager.orig_onEquippedItemsUpdated orig, HeroActiveSkillsManager self,
            bool duringHeroInit, bool duringItemTransform)
        {
            if (!isReplica(self.hero))
            {
                orig(self, duringHeroInit, duringItemTransform);
                return;
            }

            RefreshReplicaSkills(self, duringHeroInit, duringItemTransform);
        }

        dc.ui.hud.Skill? Hook_HeroActiveSkillsManager_hudGetSkillPower(
            Hook_HeroActiveSkillsManager.orig_hudGetSkillPower orig, HeroActiveSkillsManager self, int slot)
            => isReplica(self.hero) ? null : orig(self, slot);

        dc.ui.hud.Skill? Hook_Weapon_get_hudSkill(Hook_Weapon.orig_get_hudSkill orig, Weapon weapon)
            => isReplica(weapon.owner) ? null : orig(weapon);

        void Hook_Hero_onEquipedItemsChange(Hook_Hero.orig_onEquipedItemsChange orig, Hero hero,
            Ref<bool> updateHUD, Ref<bool> duringHeroInit, Ref<bool> duringItemTransform)
            => orig(hero, isReplica(hero) ? Ref<bool>.In(false) : updateHUD, duringHeroInit, duringItemTransform);
    }

    private static void RefreshReplicaSkills(HeroActiveSkillsManager self, bool duringHeroInit, bool duringItemTransform)
    {
        var isOutsideEquipmentSetup = !duringHeroInit && !duringItemTransform;
        if (isOutsideEquipmentSetup)
        {
            self.killEntities();
        }

        var inventory = self.hero.inventory;
        for (var slot = 0; slot < self.activeSkills.length; slot++)
        {
            var item = inventory.getActiveOn(slot);
            if (item == null)
            {
                continue;
            }

            var skill = HashlinkValues.ToObject<HeroActiveSkill>(self.activeSkills.getDyn(slot))
                ?? throw new InvalidOperationException($"Replica active skill slot {slot} is not initialized.");
            skill.useActiveItem(item);
            if (!duringItemTransform)
            {
                item.removeAllAffixes("ShopRerolled".AsHaxeString());
            }
        }

        self.restoreItemCooldowns();


        var powers = self.passivePowers;
        var reordered = new PassivePower?[powers.length];
        for (var slot = 0; slot < powers.length; slot++)
        {
            var power = HashlinkValues.ToObject<PassivePower>(powers.getDyn(slot));
            if (power == null)
            {
                continue;
            }

            var position = power.item.posID;
            var positionIsNegative = position < 0;
            if (positionIsNegative)
            {
                power.kill(false);
                continue;
            }

            var positionAtLeastReorderedLength = position >= reordered.Length;
            if (positionAtLeastReorderedLength)
            {
                Array.Resize(ref reordered, position + 1);
            }
            reordered[position] = power;
        }

        for (var slot = 0; slot < powers.length; slot++)
        {
            var power = reordered[slot];
            var item = inventory.getActiveOn(slot);
            var shouldRemoveAllAffixes = power == null && item != null && item.hasTag("PassivePower".AsHaxeString());
            if (shouldRemoveAllAffixes)
            {
                power = _PassivePower.s_create(self.hero, item);
                power.item.removeAllAffixes("ShopRerolled".AsHaxeString());
            }
            powers.array[slot] = power;
        }
    }
}
