namespace DeadCellsMultiplayerX.Client.World.Items;

using dc;
using dc.en;
using dc.en.inter;
using dc.pr;
using dc.tool;
using dc.ui;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using HaxeProxy.Runtime;
using Process = dc.libs.Process;

internal sealed partial class ClientItemDropHandler
{
    private const long RetryMs = 750;
    private static readonly HlAction<bool> MenuCompletion = static _ => { };

    private (Process Menu, ItemDrop Drop, Hero Hero, Game Game, uint NetId)? pickupMenu;

    private void RegisterPickupHooks()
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
        if (!this.TryGetNetId(self, out _)
            || (ReferenceEquals(by, GuestGameSession.Game?.hero) && lp == self.longPressPickup))
        {
            orig(self, by, lp);
        }
    }

    private void Hook_Hero_pickItem(Hook_Hero.orig_pickItem orig, Hero self, Entity from, InventItem item, HlAction<bool> onComplete)
    {
        if (from is not ItemDrop drop || !this.TryGetNetId(drop, out var netId))
        {
            orig(self, from, item, onComplete);
            return;
        }

        if (!session.CanRecordActions || GuestGameSession.Game is not { } game || !ReferenceEquals(self, game.hero)
            || this.pickupMenu is { Menu.destroyed: false }
            || !NativeItemDrop.IsInPickupRange(drop, self)
            || this.nextRequest.GetValueOrDefault(netId) > session.SyncedTimeMs)
        {
            return;
        }

        var inventory = self.inventory;
        var weapon = item.kind is InventItemKind.Weapon;
        if (weapon && (NativeItemDrop.IsPairedWeapon(item) || inventory.hasDualWeapon()))
        {
            return;
        }

        var count = weapon ? inventory.nbWeapons : inventory.nbActives;
        if (NativeItemDrop.FindRequiredReplacement(inventory, item) is { } requiredReplacement)
        {
            if ((uint)requiredReplacement.posID < (uint)count)
            {
                var single = new ReplaceSingleItem(drop, item, requiredReplacement, MenuCompletion, Ref<bool>.In(false));
                this.pickupMenu = (single, drop, self, game, netId);
            }
            return;
        }

        for (var slot = 0; slot < count; slot++)
        {
            var current = weapon ? inventory.getEquippedWeaponOn(slot) : inventory.getActiveOn(slot);
            if (current == null)
            {
                this.SendPickup(self, drop, netId, slot, null);
                return;
            }
        }

        Process? menu = count switch
        {
            1 => new ReplaceSingleItem(drop, item, weapon ? inventory.getEquippedWeaponOn(0) : inventory.getActiveOn(0),
                MenuCompletion, Ref<bool>.In(false)),
            > 1 => new ReplaceItem(drop, item, MenuCompletion),
            _ => null,
        };
        if (menu != null)
        {
            this.pickupMenu = (menu, drop, self, game, netId);
        }
    }

    private void Hook_ReplaceItem_onValidate(Hook_ReplaceItem.orig_onValidate orig, ReplaceItem self)
    {
        if (self.destroyed)
        {
            return;
        }

        if (this.IsPickupMenu(self))
        {
            this.ConfirmPickupMenu(self.curDesc?.ii);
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

        if (this.IsPickupMenu(self))
        {
            this.ConfirmPickupMenu(self.oldItem);
        }
        else
        {
            orig(self);
        }
    }

    private bool Hook_Inventory_canPutInBackpack(Hook_Inventory.orig_canPutInBackpack orig, Inventory self, InventItem item)
        => !(this.pickupMenu is { Menu.destroyed: false } pickup
            && pickup.Drop.item.HashlinkPointer == item.HashlinkPointer)
            && orig(self, item);

    private bool IsPickupMenu(Process menu) => this.pickupMenu?.Menu.HashlinkPointer == menu.HashlinkPointer;

    private void ConfirmPickupMenu(InventItem? replaced)
    {
        if (this.pickupMenu is { Menu.destroyed: false } pickup && replaced is { posID: >= 0 })
        {
            this.SendPickup(pickup.Hero, pickup.Drop, pickup.NetId, replaced.posID, replaced.permanentId);
        }
        this.ClosePickupMenu();
    }

    private void SendPickup(Hero hero, ItemDrop drop, uint netId, int slot, int? expectedSlotItemId)
    {
        if (!this.TryGetNetId(drop, out var currentId) || currentId != netId || drop.pickLocked
            || !NativeItemDrop.IsInPickupRange(drop, hero) || !drop.item.isUsefulFor(hero))
        {
            return;
        }

        var now = session.SyncedTimeMs;
        if (this.nextRequest.GetValueOrDefault(netId) <= now && session.RecordHeroCommand(hero, new ItemDropPickupData
        {
            NetId = netId,
            LongPress = drop.longPressPickup,
            Slot = slot,
            ExpectedSlotItemId = expectedSlotItemId,
        }))
        {
            this.nextRequest[netId] = now + RetryMs;
        }
    }

    private void ClosePickupMenu()
    {
        if (this.pickupMenu is not { } pickup)
        {
            return;
        }

        this.pickupMenu = null;
        if (!pickup.Menu.destroyed)
        {
            _SynergyUIHandler.s_resetIncludedAndExcluded();
            pickup.Menu.destroy();
            if (ReferenceEquals(GuestGameSession.Game, pickup.Game))
            {
                pickup.Game.resume();
            }
        }
    }
}
