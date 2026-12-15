namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Mobs;

using dc.en;
using dc.tool.skill;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Entities;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Heroes.Remote;
using DeadCellsMultiplayerX.Contracts.MobBehavior;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using Serilog;

internal sealed class MobSkillReplay : IDisposable
{
    private readonly HookGroup hooks = new();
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
        this.hooks.Subscribe(
            () => Hook_OldMobSkill.update += this.UpdateSkill,
            () => Hook_OldMobSkill.update -= this.UpdateSkill);

        this.hooks.Subscribe(
            () => Hook_OldSkill.isReady += this.IsSkillReady,
            () => Hook_OldSkill.isReady -= this.IsSkillReady);
        this.hooks.Subscribe(
            () => Hook_OldSkill.prepare += this.PrepareSkill,
            () => Hook_OldSkill.prepare -= this.PrepareSkill);
    }

    public void RemoveAttack(uint id) => this.actions.Remove(id);

    public void ClearAttacks() => this.actions.Clear();

    private bool IsSkillReady(Hook_OldSkill.orig_isReady orig, OldSkill self)
        => (self is OldMobSkill skill && ReferenceEquals(this.preparingFromServer, skill)) || orig(self);

    private bool PrepareSkill(Hook_OldSkill.orig_prepare orig, OldSkill self, int? data)
    {
        var shouldSkipPrepareSkill = self is OldMobSkill skill && skill.owner is Mob mob && this.store.IsReplicated(mob)
            && !ReferenceEquals(this.preparingFromServer, skill);
        if (shouldSkipPrepareSkill)
        {
            return false;
        }
        return orig(self, data);
    }

    private void UpdateSkill(Hook_OldMobSkill.orig_update orig, OldMobSkill self)
    {
        if (self.owner is not Mob mob || !this.store.IsReplicated(mob))
        {
            orig(self);
            return;
        }

        // Native manual skills still update their charge and execute, but never select a new attack.
        var manual = self.manual;
        var allowInAir = self.allowInAir;
        var interruptOnNoTarget = self.interruptOnNoTarget;
        try
        {
            self.manual = true;
            if (this.RestoreAttackTarget(mob, self))
            {
                self.allowInAir = true;
                self.interruptOnNoTarget = false;
            }
            orig(self);
        }
        finally
        {
            self.manual = manual;
            self.allowInAir = allowInAir;
            self.interruptOnNoTarget = interruptOnNoTarget;
        }
    }

    public void Dispose()
    {
        this.hooks.Dispose();
        this.actions.Clear();
    }

    public bool IsPlayingNativeAttack(Mob mob)
        => this.store.TryGetNetId(mob, out var id) && this.actions.TryGetValue(id, out var entry)
            && !entry.Ended && MobSkills.Find(mob, entry.Event.SkillId)?.chargeF > 0;

    private bool RestoreAttackTarget(Mob mob, OldMobSkill skill)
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

        return string.Equals(guid, this.session.LocalGuid, StringComparison.Ordinal) ? this.session.Actions.LocalHero : null;
    }
}
