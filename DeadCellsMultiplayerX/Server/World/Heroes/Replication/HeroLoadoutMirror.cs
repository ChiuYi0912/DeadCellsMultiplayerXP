namespace DeadCellsMultiplayerX.Server.World.Heroes.Replication;

using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Loadout;
using DeadCellsMultiplayerX.Simulation.Loadout;

/// <summary>
/// 服务端保存的客户端装备快照。
/// 动作只上报槽位，物品身份与 tiers 从这里解析。
/// </summary>
internal sealed class HeroLoadoutMirror
{
    private PlayerLoadout? loadout;
    private readonly Dictionary<EquipmentSlotKey, (ItemRef Item, long AwardId)> pendingPickups = [];
    private long lastIssuedPickupAward;

    public int BrutalityTier => this.loadout?.BrutalityTier ?? 0;

    public int SurvivalTier => this.loadout?.SurvivalTier ?? 0;

    public int TacticTier => this.loadout?.TacticTier ?? 0;

    public bool SyncLoadout(PlayerLoadout? value, long appliedPickupAward)
    {
        if (value == null)
        {
            return false;
        }

        this.loadout = value;
        var acknowledgedAward = appliedPickupAward <= this.lastIssuedPickupAward ? appliedPickupAward : 0;
        var releasedPickup = false;
        foreach (var key in this.pendingPickups.Keys.ToArray())
        {
            var (expected, awardId) = this.pendingPickups[key];
            var current = value.Get(key)?.Def;
            var matchesGrant = current != null && current.PermanentId == expected.PermanentId
                && current.ItemId == expected.ItemId && current.Kind == expected.Kind;
            var shouldRemove = acknowledgedAward >= awardId || matchesGrant;
            if (shouldRemove)
            {
                this.pendingPickups.Remove(key);
                releasedPickup = true;
            }
        }
        return releasedPickup;
    }

    public void RecordPickedUpEquipment(int slot, ItemRef item, long awardId)
    {
        var category = item.Kind == (int)dc.tool.InventItemKind.Indexes.Weapon
            ? EquipmentCategory.Weapon : EquipmentCategory.Active;
        this.pendingPickups[new EquipmentSlotKey(category, slot)] = (item, awardId);
        this.lastIssuedPickupAward = awardId;
    }

    public PlayerLoadout MergePickedUpEquipment(PlayerLoadout uploaded)
    {
        var pendingPickupsIsEmpty = this.pendingPickups.Count == 0;
        if (pendingPickupsIsEmpty)
        {
            return uploaded;
        }
        var copy = new PlayerLoadout
        {
            Version = uploaded.Version,
            Weapons = [.. uploaded.Weapons],
            Actives = [.. uploaded.Actives],
            Talisman = uploaded.Talisman,
            BrutalityTier = uploaded.BrutalityTier,
            SurvivalTier = uploaded.SurvivalTier,
            TacticTier = uploaded.TacticTier,
        };
        foreach (var (key, pickup) in this.pendingPickups)
        {
            var slots = key.Category == EquipmentCategory.Weapon ? copy.Weapons : copy.Actives;
            while (slots.Count <= key.Index)
            {
                slots.Add(new EquipmentSlot());
            }
            slots[key.Index] = LoadoutCodec.CreateSlot(pickup.Item);
        }
        return copy;
    }

    public bool TryResolve(
        EquipmentCategory category,
        int index,
        out ItemRef? item)
    {
        if (this.pendingPickups.TryGetValue(new EquipmentSlotKey(category, index), out var pickup))
        {
            item = pickup.Item;
            return true;
        }
        item = null;

        var slot = category switch
        {
            EquipmentCategory.Weapon => Get(this.loadout?.Weapons, index),
            EquipmentCategory.Active => Get(this.loadout?.Actives, index),
            EquipmentCategory.Talisman => this.loadout?.Talisman,
            _ => null,
        };

        item = LoadoutCodec.ToItemRef(slot, index);
        return item != null;
    }

    private static EquipmentSlot? Get(
        List<EquipmentSlot>? slots,
        int index)
        => slots != null && index >= 0 && index < slots.Count
            ? slots[index]
            : null;
}
