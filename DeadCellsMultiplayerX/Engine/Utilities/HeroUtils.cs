namespace DeadCellsMultiplayerX.Engine.Utilities;

using dc;
using dc.en;
using dc.tool;
using DeadCellsMultiplayerX.Contracts.Loadout;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Engine.Adapters.Snapshots;
using DeadCellsMultiplayerX.Engine.Serialization;
using DeadCellsMultiplayerX.Simulation.Loadout;
using Hashlink.Virtuals;
using HaxeProxy.Runtime;
using ModCore.Utilities;

/// <summary>
/// 采集 Hero 的同步信息。
/// 思路：每次采集同时生成动态状态、外观静态数据与版本化 Loadout；
/// Loadout 让晚加入/重连能直接恢复装备，而不必等对方第一次出手。
/// </summary>
public static class HeroUtils
{
    /// <summary>
    /// 采集一个 Hero 的同步信息
    /// </summary>
    public static (HeroSpawn spawn, HeroDynamic dyn) Collect(
        Entity hero,
        string clientId,
        long remoteTime)
    {
        var spawn = new HeroSpawn { GUID = clientId };
        var dyn = new HeroDynamic { GUID = clientId, ChangeMask = HeroDynamic.BitAll };

        FillAll(hero, spawn, dyn, remoteTime);
        return (spawn, dyn);
    }

    public static void FillAll(
        Entity e,
        HeroSpawn spawn,
        HeroDynamic dyn,
        long remoteTime)
    {
        //spawn.TypeName = e.GetType().FullName ?? string.Empty;

        if (!e.initDone)
        {
            return;
        }

        var level = LevelUtils.KeyOf(e._level);
        if (!level.IsValid)
        {
            return;
        }

        dyn.Life = e.life;
        dyn.MaxLife = e.maxLife;
        dyn.IsDead = e.destroyed || e.life <= 0;

        spawn.SubLevelId = level.SubLevelIndex;
        dyn.Affects = AffectCodec.Collect(
            (Hero)e,
            remoteTime / 1000.0,
            e.cd.baseFps);

        spawn.LevelId = level.LevelId;
        dyn.LevelId = level.LevelId;
        dyn.SubLevelIndex = level.SubLevelIndex;
        dyn.ChangeMask |= HeroDynamic.BitLevel;

        var hero = (Hero)e;
        var inventory = hero.inventory;

        var loadout = new PlayerLoadout
        {
            Weapons =
            [
                CreateSlot(inventory.getEquippedWeaponOn(0)),
                CreateSlot(inventory.getEquippedWeaponOn(1)),
            ],
            Actives =
            [
                CreateSlot(inventory.getActiveOn(0)),
                CreateSlot(inventory.getActiveOn(1)),
            ],
            Talisman = inventory.hasTalisman()
                ? CreateSlot(inventory.getTalisman())
                : null,
            BrutalityTier = hero.brutalityTier,
            SurvivalTier = hero.survivalTier,
            TacticTier = hero.tacticTier,
        };

        loadout.Version = LoadoutCodec.ComputeVersion(loadout);
        spawn.Loadout = loadout;

        if (e.spr != null)
        {
            dyn.Pos = new PosVector(
                e.cx, e.cy, e.xr, e.yr, e.dir,
                e.dx, e.dy, e.bdx, e.bdy);

            FillSkinInfo((Hero)e, spawn);
            FillGlowData(e, spawn);
        }
    }

    private static EquipmentSlot CreateSlot(InventItem? item)
        => LoadoutCodec.CreateSlot(
            item == null ? null : ItemCodec.Collect(item));

    public static void FillSkinInfo(Hero hero, HeroSpawn spawn)
    {
        var skin = hero.getSkinInfo();
        spawn.ColorMapModel = skin.model.ToString();
        spawn.ColorMapSkin = skin.colorMap.ToString();

        spawn.MainSprite ??= new SpriteInfo();
        spawn.MainSprite.AtlasName = "atlas/" + spawn.ColorMapModel + ".atlas";
        spawn.MainSprite.GroupName = hero.spr.groupName.ToString();
        spawn.MainSprite.PivotData = GameDataSerializer.Serialize(hero.spr?.pivot);
        spawn.MainSprite.Parent = spawn.GUID;
    }

    public static void FillGlowData(Entity e, HeroSpawn spawn)
    {
        if (spawn.GlowData.Count > 0)
        {
            return;
        }

        var glow = (dc.shader.GlowKey)e.spr.getShader(dc.shader.GlowKey.Class);
        if (glow == null)
        {
            return;
        }

        var array = glow.getGlowDatas();
        for (var i = 0; i < array.length; i++)
        {
            var data = array.getDyn(i);
            var virtuals = ((HaxeProxyBase)data)
                .ToVirtual<virtual_animationIntensity_animationScale_animationSpeed_animationTextureMask_inner_key_outer_power_>();
            spawn.GlowData.Add(i, GameDataSerializer.Serialize(virtuals));
        }
    }
}
