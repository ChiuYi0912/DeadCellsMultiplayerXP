namespace DeadCellsMultiplayerX.Client.Guest.Session.Upload;

using dc.en;
using dc.tool;
using dc;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Loadout;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Gameplay.Entities;
using DeadCellsMultiplayerX.Gameplay.Items;
using DeadCellsMultiplayerX.Gameplay.Serialization;
using DeadCellsMultiplayerX.Simulation.Loadout;
using Hashlink.Virtuals;
using HaxeProxy.Runtime;

internal static class LocalHeroSnapshot
{
    internal static (HeroSpawn Spawn, HeroDynamic State) Capture(
        Hero hero, string clientId, LevelKey level, long remoteTime)
    {
        var spawn = new HeroSpawn
        {
            GUID = clientId,
            LevelId = level.LevelId,
            SubLevelId = level.SubLevelIndex,
            Loadout = CollectLoadout(hero),
        };
        var state = new HeroDynamic
        {
            GUID = clientId,
            ChangeMask = HeroDynamic.BitAll,
            LevelId = level.LevelId,
            SubLevelIndex = level.SubLevelIndex,
            Life = hero.life,
            MaxLife = hero.maxLife,
            IsDead = hero.destroyed || hero.life <= 0,
            Affects = AffectCodec.Collect(hero, remoteTime / 1000.0, hero.cd.baseFps),
            Pos = new PosVector(hero.cx, hero.cy, hero.xr, hero.yr, hero.dir, hero.dx, hero.dy, hero.bdx, hero.bdy),
        };
        FillSkinInfo(hero, spawn);
        FillGlowData(hero, spawn);
        return (spawn, state);
    }

    internal static PlayerLoadout CollectLoadout(Hero hero)
    {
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
        return loadout;
    }

    private static EquipmentSlot CreateSlot(InventItem? item)
        => LoadoutCodec.CreateSlot(
            item == null ? null : ItemCodec.Collect(item));

    private static void FillSkinInfo(Hero hero, HeroSpawn spawn)
    {
        var skin = hero.getSkinInfo();
        spawn.ColorMapModel = skin.model.ToString();
        spawn.ColorMapSkin = skin.colorMap.ToString();

        spawn.MainSprite.AtlasName = "atlas/" + spawn.ColorMapModel + ".atlas";
        spawn.MainSprite.GroupName = hero.spr.groupName.ToString();
        spawn.MainSprite.PivotData = GameDataSerializer.Serialize(hero.spr.pivot);
        spawn.MainSprite.Parent = spawn.GUID;
    }

    private static void FillGlowData(Entity e, HeroSpawn spawn)
    {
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
