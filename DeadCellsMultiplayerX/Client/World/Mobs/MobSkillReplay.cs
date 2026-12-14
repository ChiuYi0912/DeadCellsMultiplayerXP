namespace DeadCellsMultiplayerX.Client.World.Mobs;

using dc.en;
using dc.tool.skill;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.World.Entities;
using DeadCellsMultiplayerX.Client.World.Heroes.Remote;
using DeadCellsMultiplayerX.Contracts.MobBehavior;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using Serilog;

internal sealed class MobSkillReplay
{
    private static readonly ILogger Logger = Log.ForContext<MobSkillReplay>();
    private readonly GuestGameSession session;
    private readonly ClientEntityStore store;
    private readonly RemoteHeroes heroes;
    private readonly Dictionary<uint, (MobModifierEvent Event, bool Ended)> actions = [];
    private OldMobSkill? preparingFromServer;

    public MobSkillReplay(
        GuestGameSession session,
        ClientEntityStore store,
        RemoteHeroes heroes)
    {
        this.session = session;
        this.store = store;
        this.heroes = heroes;
    }

    public void RemoveAttack(uint id) => this.actions.Remove(id);

    public void ClearAttacks() => this.actions.Clear();

    public bool IsPreparingFromServer(OldMobSkill skill) => ReferenceEquals(this.preparingFromServer, skill);

    public bool IsPlayingNativeAttack(Mob mob)
        => this.store.TryGetNetId(mob, out var id) && this.actions.TryGetValue(id, out var entry)
            && !entry.Ended && MobSkills.Find(mob, entry.Event.SkillId)?.chargeF > 0;

    public bool RestoreAttackTarget(Mob mob, OldMobSkill skill)
    {
        if (!this.TryGetAttack(mob, skill, out var action))
        {
            return false;
        }

        var hero = this.ResolveTargetHero(action.TargetGuid);
        var hasActiveHero = hero != null && !hero.destroyed && ReferenceEquals(hero._level, mob._level);
        if (hasActiveHero)
        {
            mob.setAttackTarget(hero);
            mob.setNemesisTarget(hero);
        }
        return true;
    }

    public bool TryGetAttack(Mob mob, OldMobSkill skill, out MobModifierEvent action)
    {
        if (this.store.TryGetNetId(mob, out var id))
        {
            var tryGetValueAndSkillIdMatchesToString = this.actions.TryGetValue(id, out var entry)
            && !entry.Ended && this.session.SyncedTimeMs - entry.Event.ServerTimeMs <= 30_000
            && entry.Event.SkillId == skill.id.ToString();
            if (tryGetValueAndSkillIdMatchesToString)
            {
                action = entry.Event;
                return true;
            }
        }

        action = null!;
        return false;
    }

    public void Replay(Mob mob, MobModifierEvent evt)
    {
        var cannotReplay = evt.Kind is not (MobModifierEventKind.ActionStarted or MobModifierEventKind.ActionEnded)
            || evt.ActionId <= 0 || (evt.Kind == MobModifierEventKind.ActionStarted && string.IsNullOrEmpty(evt.SkillId));
        if (cannotReplay)
        {
            return;
        }

        var tryGetValueAndActionIdAtLeastActionId = this.actions.TryGetValue(evt.NetId, out var current) && current.Event.ActionId >= evt.ActionId;
        if (tryGetValueAndActionIdAtLeastActionId)
        {
            var kindMatchesActionEndedAndNotEnded = evt.Kind == MobModifierEventKind.ActionEnded && current.Event.ActionId == evt.ActionId && !current.Ended;
            if (kindMatchesActionEndedAndNotEnded)
            {
                this.actions[evt.NetId] = (evt, true);
                if (MobSkills.Find(mob, current.Event.SkillId) is { chargeF: > 0 } charging)
                {
                    charging.interrupt();
                }
            }
            return;
        }

        this.actions[evt.NetId] = (evt, evt.Kind == MobModifierEventKind.ActionEnded);
        var kindMatchesActionEndedNow = evt.Kind == MobModifierEventKind.ActionEnded;
        if (kindMatchesActionEndedNow)
        {
            return;
        }

        var skill = MobSkills.Find(mob, evt.SkillId);
        if (skill == null)
        {
            Logger.Warning("Mob action skill missing: mob={NetId} skill={SkillId} action={ActionId}",
                evt.NetId, evt.SkillId, evt.ActionId);
            return;
        }

        var data = evt.SkillRatio is double value && double.IsFinite(value) && value is >= int.MinValue and <= int.MaxValue
            ? (int?)value : null;
        var hasTarget = !string.IsNullOrEmpty(evt.TargetGuid);
        var hero = hasTarget ? this.ResolveTargetHero(evt.TargetGuid) : null;
        var hasTargetAndHero = hasTarget && (hero == null || hero.destroyed || !ReferenceEquals(hero._level, mob._level));
        if (hasTargetAndHero)
        {
            Logger.Warning("Mob action target unavailable: mob={NetId} skill={SkillId} action={ActionId} target={TargetGuid}",
                evt.NetId, evt.SkillId, evt.ActionId, evt.TargetGuid);
            return;
        }

        var previous = this.preparingFromServer;
        this.preparingFromServer = skill;
        try
        {
            var hasHeroNow = hero != null;
            if (hasHeroNow)
            {
                mob.setAttackTarget(hero);
                mob.setNemesisTarget(hero);
            }
            var prepared = hero == null ? skill.prepare(data) : skill.prepareOnOwnerTarget(true, data);
            if (!prepared)
            {
                Logger.Warning("Mob action preparation rejected: mob={NetId} skill={SkillId} action={ActionId}",
                    evt.NetId, evt.SkillId, evt.ActionId);
            }
        }
        finally
        {
            this.preparingFromServer = previous;
        }
    }

    private Hero? ResolveTargetHero(string guid)
    {
        if (!string.IsNullOrEmpty(guid))
        {
            var tryGetActionProxyAndNotDestroyed = this.heroes.TryGetActionProxy(guid, out var proxy)
            && proxy.Hero != null
            && !proxy.Hero.destroyed;
            if (tryGetActionProxyAndNotDestroyed)
            {
                proxy.SetPlaceholderVitals();
                return proxy.Hero;
            }
        }

        return string.Equals(guid, this.session.LocalGuid, StringComparison.Ordinal) ? this.session.LocalHero : null;
    }
}
