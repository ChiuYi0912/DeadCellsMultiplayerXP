namespace DeadCellsMultiplayerX.Engine.Adapters.Heroes;

using dc.en;
using dc.en.hero;
using dc.hl.types;
using dc.pr;
using dc.tool;
using DeadCellsMultiplayerX.Engine.Adapters.Snapshots;
using HaxeProxy.Runtime;
using ModCore.Utilities;

/// <summary>
/// Creates and tears down the hidden Beheaded used by both the client replay
/// proxy and the server combat proxy.  The two roles differ only in sprite
/// setup and visibility; team/opposing setup is shared.
/// </summary>
internal static class HeroProxyFactory
{
    /// <summary>
    /// Client replay proxy: visible=false, sprite copied from the local hero.
    /// </summary>
    public static void InitializeClient(Beheaded hero, Level level, Hero reference)
    {
        hero.init();
        hero._level = level;
        hero._targetable = false;
        hero._team = level.teamHero;

        hero.createAttackSource();
        hero.createAttackTarget();

        hero.life = 1000;
        hero.maxLife = 1000;

        EnsureOpposing(level.teamHero, level.teamMob);
        EnsureOpposing(level.teamHero, level.teamProp);
        EnsureOpposing(level.teamMob, level.teamHero);
        EnsureOpposing(level.teamProp, level.teamHero);

        hero.initSprite(
            reference.spr.lib,
            reference.spr.groupName,
            null, null, null, false, null, null);

        hero.heroHead.init(level, null, Ref<bool>.In(false));
        hero.heroHead.hero = hero;
        hero.setHeadDepth(dc.Const.Class.DP_ROOM_MAIN_HERO);

        hero.visible = false;
        hero.spr.visible = false;
    }

    /// <summary>
    /// Server combat proxy: visible and targetable via later SetCombatEnabled.
    /// </summary>
    public static void InitializeServer(Beheaded hero, Level level, int cx, int cy, int life)
    {
        hero._targetable = false;
        hero.wakeup(level, cx, cy);

        hero.setHeadDepth(dc.Const.Class.DP_ROOM_MAIN_HERO);

        hero.life = life;
        hero.maxLife = life;
        hero.visible = true;
        hero.spr.visible = true;

        EnsureOpposing(level.teamHero, level.teamMob);
        EnsureOpposing(level.teamHero, level.teamProp);
        EnsureOpposing(level.teamMob, level.teamHero);
        EnsureOpposing(level.teamProp, level.teamHero);
    }

    public static void EnsureOpposing(Team? a, Team? b)
    {
        if (a == null || b == null || ReferenceEquals(a, b))
        {
            return;
        }

        var opposing = a.opposingTeams;
        if (opposing == null)
        {
            opposing = (ArrayObj)ArrayUtils.CreateDyn().array;
            a.opposingTeams = opposing;
        }

        for (var i = 0; i < opposing.length; i++)
        {
            if (ReferenceEquals(
                    AffectCodec.ToObject<Team>(opposing.getDyn(i)), b))
            {
                return;
            }
        }

        _ = opposing.push(b);
    }

    /// <summary>Client proxy disposal: clears the level reference directly.</summary>
    public static void DisposeClient(Beheaded hero)
    {
        if (hero == null)
        {
            return;
        }

        var wasDestroyed = hero.destroyed;
        List<Exception>? errors = null;
        try
        {
            DestroyPowers(hero);
        }
        catch (Exception ex)
        {
            (errors ??= []).Add(ex);
        }
        try
        {
            DisposeSleepingManagers(hero);
        }
        catch (Exception ex)
        {
            (errors ??= []).Add(ex);
        }
        try
        {
            if (hero._team != null && hero._targetable)
            {
                _ = hero.set_targetable(false);
            }
        }
        catch (Exception ex)
        {
            (errors ??= []).Add(ex);
        }
        try
        {
            hero._team?.removeMember(hero);
        }
        catch (Exception ex)
        {
            (errors ??= []).Add(ex);
        }
        try
        {
            if (hero._level != null && !hero.destroyed)
            {
                hero.destroy();
            }
        }
        catch (Exception ex)
        {
            (errors ??= []).Add(ex);
        }
        try
        {
            // Preserve the native already-destroyed guard. Partial initialization
            // still needs dispose even if no level was assigned yet.
            if (!wasDestroyed)
            {
                hero.dispose();
            }
        }
        catch (Exception ex)
        {
            (errors ??= []).Add(ex);
        }
        finally
        {
            hero._level = null;
            hero._team = null;
        }
        if (errors != null)
        {
            throw new AggregateException("Client hero proxy cleanup failed", errors);
        }
    }

    /// <summary>Server proxy disposal: uses set_level(null).</summary>
    public static void DisposeServer(Beheaded hero)
    {
        if (hero == null)
        {
            return;
        }

        DestroyPowers(hero);
        DisposeSleepingManagers(hero);
        if (hero._team != null)
        {
            if (hero._targetable)
            {
                _ = hero.set_targetable(false);
            }

            hero._team.removeMember(hero);
        }

        if (!hero.destroyed)
        {
            if (hero._level != null)
            {
                hero.destroy();
            }
            hero.dispose();
        }
        if (hero._level != null)
        {
            _ = hero.set_level(null);
        }

        hero._team = null;
    }

    /// <summary>持续 Power 必须在 Hero 失去关卡引用之前销毁。</summary>
    private static void DestroyPowers(Hero hero)
    {
        var powers = hero._level?.powers;
        if (powers == null)
        {
            return;
        }
        for (var i = powers.length - 1; i >= 0; i--)
        {
            dc.Power? power = AffectCodec.ToObject<dc.Power>(powers.getDyn(i));
            if (power is { destroyed: false } && ReferenceEquals(power.owner, hero))
            {
                power.destroy();
            }
        }
    }

    private static void DisposeSleepingManagers(Hero hero)
    {
        if (hero.awake)
        {
            return; // 原生 Hero.dispose 会处理唤醒过的管理器，不能重复释放。
        }
        try
        {
            hero.weaponsManager?.dispose();
        }
        finally
        {
            try
            {
                hero.mainSkillsManager?.dispose();
            }
            finally
            {
                hero.activeSkillsManager?.dispose();
            }
        }
    }
}
