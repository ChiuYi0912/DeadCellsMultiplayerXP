namespace DeadCellsMultiplayerX.Engine.Adapters.Heroes;

using dc.en;
using dc.tool;
using dc.tool.hero;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Engine.Adapters.Snapshots;

/// <summary>同步执行前解析原生槽位；只借用实例，不创建、替换或释放装备。</summary>
internal static class HeroSyncNative
{
    public static HeroExecutionState CaptureExecutionState(Hero hero) => new()
    {
        CX = hero.cx,
        CY = hero.cy,
        XR = hero.xr,
        YR = hero.yr,
        Dir = hero.dir,
        DX = hero.dx,
        DY = hero.dy,
        BrutalityTier = hero.brutalityTier,
        SurvivalTier = hero.survivalTier,
        TacticTier = hero.tacticTier,
    };

    public static HeroRejection ResolveWeapon(Hero hero, int slot, int permanentId, out Weapon? weapon)
    {
        weapon = null;
        if (slot is < 0 or > 1)
        {
            return HeroRejection.InvalidSlot;
        }

        if (hero.destroyed || hero._level == null)
        {
            return HeroRejection.GhostUnavailable;
        }

        var item = hero.inventory?.getEquippedWeaponOn(slot);
        var weapons = hero.weaponsManager?.mainWeapons;
        if (item == null || item.permanentId != permanentId || weapons == null || slot >= weapons.length)
        {
            return HeroRejection.LoadoutUnavailable;
        }

        weapon = AffectCodec.ToObject<Weapon>(weapons.getDyn(slot));
        if (weapon == null || weapon.destroyed || !ReferenceEquals(weapon.item, item)
            || !ReferenceEquals(weapon.owner, hero))
        {
            weapon = null;
            return HeroRejection.ExecutionFailed;
        }

        return HeroRejection.None;
    }

    public static HeroRejection ResolveSkill(Hero hero, int slot, int permanentId, out HeroActiveSkill? skill)
    {
        skill = null;
        if (slot is < 0 or > 1)
        {
            return HeroRejection.InvalidSlot;
        }

        if (hero.destroyed || hero._level == null)
        {
            return HeroRejection.GhostUnavailable;
        }

        var item = hero.inventory?.getActiveOn(slot);
        var skills = hero.activeSkillsManager?.activeSkills;
        if (item == null || item.permanentId != permanentId || skills == null || slot >= skills.length)
        {
            return HeroRejection.LoadoutUnavailable;
        }

        skill = AffectCodec.ToObject<HeroActiveSkill>(skills.getDyn(slot));
        return skill == null ? HeroRejection.ExecutionFailed : HeroRejection.None;
    }

    public static bool HasCycle(Weapon weapon, int cycle)
        => cycle >= 0 && weapon.skills != null && cycle < weapon.skills.length;

    public static bool MatchesIdentity(InventItem item, ItemRef snapshot)
        => item.permanentId == snapshot.PermanentId
            && (int)item.kind.Index == snapshot.Kind
            && ItemCodec.GetItemId(item) == snapshot.ItemId;

    public static bool TryRestoreExecutionState(Hero hero, HeroExecutionState state)
    {
        if (hero.destroyed || hero._level == null
            || !double.IsFinite(state.XR) || !double.IsFinite(state.YR)
            || !double.IsFinite(state.DX) || !double.IsFinite(state.DY)
            || state.Dir is not (-1 or 1))
        {
            return false;
        }

        hero.setPosCase(state.CX, state.CY, state.XR, state.YR);
        hero.dir = state.Dir;
        hero.dx = state.DX;
        hero.dy = state.DY;
        hero.setBrutalityTier(state.BrutalityTier);
        hero.setSurvivalTier(state.SurvivalTier);
        hero.setTacticTier(state.TacticTier);
        return true;
    }

    public static void RestoreHudIcon(int slot)
    {
        var skills = dc.ui.HUD.Class.ME?.skillPowers;
        if (skills != null && slot >= 0 && slot < skills.length
            && skills.getDyn(slot) is dc.ui.hud.Skill skill)
        {
            skill.showIcon();
        }
    }
}
