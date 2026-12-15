namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Heroes.Remote;

using dc.libs.heaps.slib;
using dc.shader;
using dc;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Serialization;
using Hashlink.Virtuals;
using ModCore.Utilities;

/// <summary>Applies network appearance data to the visible actor's sprite.</summary>
internal sealed class RemoteHeroAppearance(RemoteHero owner)
{
    private readonly RemoteHero owner = owner;
    private HeroSpawn? appliedSpawn;

    internal static void RegisterGlowSupport(HookGroup hooks)
        => hooks.Subscribe(
            () => Hook_GlowKey.applyGlowData += EnsureGlowSlot,
            () => Hook_GlowKey.applyGlowData -= EnsureGlowSlot
        );

    private static void EnsureGlowSlot(Hook_GlowKey.orig_applyGlowData orig, GlowKey key, int index,
        virtual_animationIntensity_animationScale_animationSpeed_animationTextureMask_inner_key_outer_power_ data)
    {
        var needsMoreGlowColors = key.colorsCount__ <= index;
        if (needsMoreGlowColors)
        {
            key.colorsCount__ = index + 1;
            key.constModified = true;
        }

        orig(key, index, data);
    }

    public void Invalidate() => this.appliedSpawn = null;

    public bool TryRefreshFromSpawn(HeroSpawn spawn)
    {
        if (!this.owner.IsActive || ReferenceEquals(this.appliedSpawn, spawn) || string.IsNullOrEmpty(spawn.ColorMapModel)
            || string.IsNullOrEmpty(spawn.ColorMapSkin) || spawn.MainSprite == null)
        {
            return false;
        }

        var hasAppliedSpawnAndHasSameAppearance = this.appliedSpawn != null && spawn.HasSameAppearance(this.appliedSpawn);
        if (hasAppliedSpawnAndHasSameAppearance)
        {
            this.appliedSpawn = spawn;
            return false;
        }

        var library = Assets.Class.lib.get(spawn.MainSprite.AtlasName.AsHaxeString());
        if (library == null)
        {
            return false;
        }
        var group = spawn.MainSprite.GroupName.AsHaxeString();
        var normalMap = library.getNormalMapFromGroup(group);
        this.owner.initSprite(library, group, null, null, null, true, null, normalMap);
        if (this.owner.spr == null)
        {
            return false;
        }
        this.owner.spr.pivot.copyFrom(
            GameDataSerializer.Deserialize<SpritePivot>(spawn.MainSprite.PivotData));
        this.owner.setColorMap(spawn.ColorMapModel.AsHaxeString(), spawn.ColorMapSkin.AsHaxeString(), null);
        foreach (var (index, data) in spawn.GlowData)
        {
            if (data == null)
            {
                continue;
            }
            this.owner.setGlowData(index,
                GameDataSerializer.Deserialize<virtual_animationIntensity_animationScale_animationSpeed_animationTextureMask_inner_key_outer_power_>(data),
                this.owner.spr);
        }
        this.appliedSpawn = spawn;
        return true;
    }
}
