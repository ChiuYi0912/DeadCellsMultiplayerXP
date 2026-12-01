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
    private readonly Dictionary<EquipmentSlotKey, ItemRef> pendingPickups = [];

    public int BrutalityTier => this.loadout?.BrutalityTier ?? 0;

    public int SurvivalTier => this.loadout?.SurvivalTier ?? 0;

    public int TacticTier => this.loadout?.TacticTier ?? 0;

    public bool TrySyncLoadout(PlayerLoadout? value)
    {
        if (value == null)
        {
            return false;
        }

        this.loadout = value;
        foreach (var key in this.pendingPickups.Keys.ToArray())
        {
            var expected = this.pendingPickups[key];
            if (value.Get(key)?.Def is { } current && current.PermanentId == expected.PermanentId
                && current.ItemId == expected.ItemId && current.Kind == expected.Kind)
            {
                this.pendingPickups.Remove(key);
            }
        }
        return true;
    }

    public void RecordPickedUpEquipment(int slot, ItemRef item)
    {
        var category = item.Kind == (int)dc.tool.InventItemKind.Indexes.Weapon
            ? EquipmentCategory.Weapon : EquipmentCategory.Active;
        this.pendingPickups[new EquipmentSlotKey(category, slot)] = item;
    }

    public PlayerLoadout MergePickedUpEquipment(PlayerLoadout uploaded)
    {
        if (this.pendingPickups.Count == 0)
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
        foreach (var (key, item) in this.pendingPickups)
        {
            var slots = key.Category == EquipmentCategory.Weapon ? copy.Weapons : copy.Actives;
            while (slots.Count <= key.Index)
            {
                slots.Add(new EquipmentSlot());
            }
            slots[key.Index] = LoadoutCodec.CreateSlot(item);
        }
        return copy;
    }

    public bool TryResolve(
        EquipmentCategory category,
        int index,
        out ItemRef? item)
    {
        if (this.pendingPickups.TryGetValue(new EquipmentSlotKey(category, index), out item))
        {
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
