namespace DeadCellsMultiplayerX.Client.World.Items;

using dc;
using dc.en;
using dc.en.inter;
using dc.pr;
using dc.tool;
using dc.ui;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Items;
using HaxeProxy.Runtime;
using Process = dc.libs.Process;

/// <summary>Owns the local pickup menu and sends the selected slot to the server.</summary>
internal sealed class ClientItemDropPickupInteraction(
    GuestGameSession session, IClientItemDropLookup drops, LocalHeroItemDropPickup confirmedPickup) : IDisposable
{
    private const long PickupRetryIntervalMs = 750;
    private static readonly HlAction<bool> IgnoreMenuCompletion = static _ => { };

    private readonly HookGroup hooks = new();
    private readonly Dictionary<uint, long> nextPickupRequestAtMs = [];
    private PickupMenu? activeMenu;

    private readonly record struct PickupMenu(Process Native, ItemDrop Drop, Hero Hero, Game Game, uint NetId);

    public void RegisterHooks()
    {
        this.hooks.Subscribe(
            () => Hook_ItemDrop.onActivate += this.Hook_ItemDrop_onActivate,
            () => Hook_ItemDrop.onActivate -= this.Hook_ItemDrop_onActivate);
        this.hooks.Subscribe(
            () => Hook_Hero.pickItem += this.Hook_Hero_pickItem,
            () => Hook_Hero.pickItem -= this.Hook_Hero_pickItem);
        this.hooks.Subscribe(
            () => Hook_ReplaceItem.onValidate += this.Hook_ReplaceItem_onValidate,
            () => Hook_ReplaceItem.onValidate -= this.Hook_ReplaceItem_onValidate);
        this.hooks.Subscribe(
            () => Hook_ReplaceSingleItem.onValidate += this.Hook_ReplaceSingleItem_onValidate,
            () => Hook_ReplaceSingleItem.onValidate -= this.Hook_ReplaceSingleItem_onValidate);
        this.hooks.Subscribe(
            () => Hook_Inventory.canPutInBackpack += this.Hook_Inventory_canPutInBackpack,
            () => Hook_Inventory.canPutInBackpack -= this.Hook_Inventory_canPutInBackpack);
    }

    private void Hook_ItemDrop_onActivate(Hook_ItemDrop.orig_onActivate orig, ItemDrop self, Hero by, bool lp)
    {
        var canUseNativePickup = !drops.TryGetNetId(self, out _)
            || (ReferenceEquals(by, GuestGameSession.Game?.hero) && lp == self.longPressPickup);
        if (canUseNativePickup)
        {
            orig(self, by, lp);
        }
    }

    private void Hook_Hero_pickItem(Hook_Hero.orig_pickItem orig, Hero self, Entity from, InventItem item, HlAction<bool> onComplete)
    {
        if (confirmedPickup.IsReplayingPickup(self, item)
            || from is not ItemDrop drop || !drops.TryGetNetId(drop, out var netId))
        {
            orig(self, from, item, onComplete);
            return;
        }

        this.RequestPickupOrOpenMenu(self, drop, item, netId);
    }

    private void RequestPickupOrOpenMenu(Hero hero, ItemDrop drop, InventItem item, uint netId)
    {
        var game = session.CanRecordActions ? GuestGameSession.Game : null;
        if (game == null)
        {
            return;
        }

        var shouldSkipPickupRequest = !ReferenceEquals(hero, game.hero)
            || this.activeMenu is { Native.destroyed: false }
            || !EquipmentDrops.IsInPickupRange(drop, hero)
            || this.nextPickupRequestAtMs.GetValueOrDefault(netId) > session.SyncedTimeMs;
        if (shouldSkipPickupRequest)
        {
            return;
        }

        var inventory = hero.inventory;
        var weapon = item.kind is InventItemKind.Weapon;
        var weaponAndEquipmentDrops = weapon && (EquipmentDrops.IsPairedWeapon(item) || inventory.hasDualWeapon());
        if (weaponAndEquipmentDrops)
        {
            return;
        }

        var count = weapon ? inventory.nbWeapons : inventory.nbActives;
        var requiredReplacement = EquipmentDrops.FindRequiredReplacement(inventory, item);
        if (requiredReplacement != null)
        {
            var posIDBelowCount = (uint)requiredReplacement.posID < (uint)count;
            if (posIDBelowCount)
            {
                var single = new ReplaceSingleItem(drop, item, requiredReplacement, IgnoreMenuCompletion, Ref<bool>.In(false));
                this.activeMenu = new(single, drop, hero, game, netId);
            }
            return;
        }

        for (var slot = 0; slot < count; slot++)
        {
            var current = weapon ? inventory.getEquippedWeaponOn(slot) : inventory.getActiveOn(slot);
            var currentIsMissing = current == null;
            if (currentIsMissing)
            {
                this.RequestPickup(hero, drop, netId, slot, null);
                return;
            }
        }

        Process? menu = count switch
        {
            1 => new ReplaceSingleItem(drop, item, weapon ? inventory.getEquippedWeaponOn(0) : inventory.getActiveOn(0),
                IgnoreMenuCompletion, Ref<bool>.In(false)),
            > 1 => new ReplaceItem(drop, item, IgnoreMenuCompletion),
            _ => null,
        };
        if (menu != null)
        {
            this.activeMenu = new(menu, drop, hero, game, netId);
        }
    }

    private void Hook_ReplaceItem_onValidate(Hook_ReplaceItem.orig_onValidate orig, ReplaceItem self)
    {
        if (self.destroyed)
        {
            return;
        }

        if (this.OwnsMenu(self))
        {
            this.RequestSelectedPickup(self.curDesc?.ii);
        }
        else
        {
            orig(self);
        }
    }

    private void Hook_ReplaceSingleItem_onValidate(Hook_ReplaceSingleItem.orig_onValidate orig, ReplaceSingleItem self)
    {
        if (self.destroyed)
        {
            return;
        }

        if (this.OwnsMenu(self))
        {
            this.RequestSelectedPickup(self.oldItem);
        }
        else
        {
            orig(self);
        }
    }

    private bool Hook_Inventory_canPutInBackpack(Hook_Inventory.orig_canPutInBackpack orig, Inventory self, InventItem item)
        => !(this.activeMenu is { Native.destroyed: false } pickup
            && pickup.Drop.item.HashlinkPointer == item.HashlinkPointer)
            && orig(self, item);

    private bool OwnsMenu(Process menu) => this.activeMenu?.Native.HashlinkPointer == menu.HashlinkPointer;

    private void RequestSelectedPickup(InventItem? replaced)
    {
        if (this.activeMenu is { Native.destroyed: false } pickup && replaced is { posID: >= 0 })
        {
            this.RequestPickup(pickup.Hero, pickup.Drop, pickup.NetId, replaced.posID, replaced.permanentId);
        }
        this.ClosePickupMenu();
    }

    private void RequestPickup(Hero hero, ItemDrop drop, uint netId, int slot, int? expectedSlotItemId)
    {
        var cannotRequestPickup = !drops.TryGetNetId(drop, out var currentId) || currentId != netId || drop.pickLocked
            || !EquipmentDrops.IsInPickupRange(drop, hero) || !drop.item.isUsefulFor(hero);
        if (cannotRequestPickup)
        {
            return;
        }

        var now = session.SyncedTimeMs;
        var queuedItemPickupRequest = this.nextPickupRequestAtMs.GetValueOrDefault(netId) <= now && session.RecordHeroCommand(hero, new ItemDropPickupData
        {
            NetId = netId,
            LongPress = drop.longPressPickup,
            Slot = slot,
            ExpectedSlotItemId = expectedSlotItemId,
        });
        if (queuedItemPickupRequest)
        {
            this.nextPickupRequestAtMs[netId] = now + PickupRetryIntervalMs;
        }
    }

    public void ForgetClosedMenu()
    {
        var activeMenuHasMatchingValue = this.activeMenu is { Native.destroyed: true };
        if (activeMenuHasMatchingValue)
        {
            this.activeMenu = null;
        }
    }

    public void OnDropDespawned(uint netId)
    {
        var activeMenuNetIdMatchesNetId = this.activeMenu?.NetId == netId;
        if (activeMenuNetIdMatchesNetId)
        {
            this.ClosePickupMenu();
        }
        this.nextPickupRequestAtMs.Remove(netId);
    }

    public void ResetPickupState()
    {
        this.ClosePickupMenu();
        this.nextPickupRequestAtMs.Clear();
    }

    private void ClosePickupMenu()
    {
        var activeMenu = this.activeMenu;
        if (!activeMenu.HasValue)
        {
            return;
        }

        var pickup = activeMenu.Value;
        this.activeMenu = null;
        if (!pickup.Native.destroyed)
        {
            _SynergyUIHandler.s_resetIncludedAndExcluded();
            pickup.Native.destroy();
            if (ReferenceEquals(GuestGameSession.Game, pickup.Game))
            {
                pickup.Game.resume();
            }
        }
    }

    public void Dispose()
    {
        this.hooks.Dispose();
        this.ResetPickupState();
    }
}
