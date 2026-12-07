namespace DeadCellsMultiplayerX.Server.World.Mobs.Combat;

using dc;
using dc.en;
using dc.en.hero;
using dc.en.mob;
using dc.en.mob.boss.giant;
using dc.pow;
using dc.pr;
using dc.tool.mv;
using dc.tool.skill;
using DeadCellsMultiplayerX.Engine.Adapters.Snapshots;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Server.World.Actors;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using HaxeProxy.Runtime;

/// <summary>Maintains native Mob threat scores and chooses eligible server Hero targets.</summary>
internal sealed class ServerMobThreat : ServerActorComponent, IServerMobThreat
{
    private const long TargetCheckIntervalMs = 100;
    private const double FirstSightThreat = 5;
    private const double FullHealthThreat = 100;
    private const double MinimumSwitchLead = 3;
    private const double SwitchLeadRatio = 0.15;
    private const long SwitchDelayMs = 400;
    private const long UnreachableDelayMs = 800;
    private const int TauntedAffect = 85;

    private readonly ServerHeroManager heroes;
    private readonly ServerEntityRegistry mobs;
    private readonly Func<Game?> gameProvider;
    private readonly Func<long> clock;
    private readonly HookGroup hooks = new();
    private readonly Dictionary<nint, ThreatEncounter> encounters = [];
    private nint detectingThreat;
    private nint settingNemesis;
    private bool applyingTaunt;
    private DamageSample? activeDamage;
    private long nextTargetCheckMs;

    public event Action<Mob, Hero?>? SelectingTarget;
    public event Action<Mob>? ThreatUpdated;

    private enum Fixation { Pursuit, Taunt, Script }

    private sealed class ThreatEncounter
    {
        public int MaxLife;
        public HashSet<nint>? Discovered;
        public HashSet<nint>? BlockedPursuits;
        public long LastContactAt;
        public long NextSelectionAt;
        public long NextSwitchAt;
        public long? UnreachableSince;
        public nint UnreachableTarget;
        public nint FixatedTarget;
        public Fixation FixationKind;
    }

    private sealed class DamageSample(nint mob, DamageSample? previous)
    {
        public nint Mob { get; } = mob;
        public DamageSample? Previous { get; } = previous;
        public int NestedDamage { get; set; }
    }

    public ServerMobThreat(ServerHeroManager heroes, ServerEntityRegistry mobs, Func<Game?> gameProvider, Func<long> clock)
    {
        this.heroes = heroes;
        this.mobs = mobs;
        this.gameProvider = gameProvider;
        this.clock = clock;
        this.hooks.Subscribe(
            () => this.heroes.CombatTargetInvalidated += this.OnCombatTargetInvalidated,
            () => this.heroes.CombatTargetInvalidated -= this.OnCombatTargetInvalidated);
        this.hooks.Subscribe(
            () => Hook_Mob.updateThreat += this.Hook_Mob_updateThreat,
            () => Hook_Mob.updateThreat -= this.Hook_Mob_updateThreat);
        this.hooks.Subscribe(
            () => Hook_Mob.setNemesisTarget += this.Hook_Mob_setNemesisTarget,
            () => Hook_Mob.setNemesisTarget -= this.Hook_Mob_setNemesisTarget);
        this.hooks.Subscribe(
            () => Hook_Mob.addThreat += this.Hook_Mob_addThreat,
            () => Hook_Mob.addThreat -= this.Hook_Mob_addThreat);
        this.hooks.Subscribe(
            () => Hook_Mob.reduceThreat += this.Hook_Mob_reduceThreat,
            () => Hook_Mob.reduceThreat -= this.Hook_Mob_reduceThreat);
        this.hooks.Subscribe(
            () => Hook_Mob.setAttackTarget += this.Hook_Mob_setAttackTarget,
            () => Hook_Mob.setAttackTarget -= this.Hook_Mob_setAttackTarget);
        this.hooks.Subscribe(
            () => Hook_Mob.clearNemesisTarget += this.Hook_Mob_clearNemesisTarget,
            () => Hook_Mob.clearNemesisTarget -= this.Hook_Mob_clearNemesisTarget);
        this.hooks.Subscribe(
            () => Hook_Taunt.playEffect += this.Hook_Taunt_playEffect,
            () => Hook_Taunt.playEffect -= this.Hook_Taunt_playEffect);
    }

    public bool IsValidTarget(Mob mob, ServerHero hero)
    {
        if (mob.destroyed || !hero.CanBeMobTarget)
        {
            return false;
        }
        var level = mob._level;
        return level != null && hero.Hero._level?.HashlinkPointer == level.HashlinkPointer;
    }

    public bool TryGetTargetHero(Mob mob, Entity? entity, out ServerHero hero)
        => this.heroes.TryGet(entity, out hero) && this.IsValidTarget(mob, hero);

    public ServerHero? ResolveBossTarget(Mob mob)
    {
        if (this.TryGetTargetHero(mob, mob.aTarget, out var target)
            || this.TryGetTargetHero(mob, mob.nemesisTarget, out target))
        {
            return target;
        }
        var map = mob.destroyed ? null : mob._level?.map;
        if (map == null)
        {
            return null;
        }

        var room = GetBossRoom(mob);
        ServerHero? nearest = null;
        var nearestDistance = double.PositiveInfinity;
        foreach (var hero in this.heroes.Heroes)
        {
            if (!this.IsValidTarget(mob, hero) || (room != null
                && map.getRoomAt(hero.Hero.cx, hero.Hero.cy)?.HashlinkPointer != room.HashlinkPointer))
            {
                continue;
            }

            var dx = (double)hero.Hero.cx - mob.cx;
            var dy = (double)hero.Hero.cy - mob.cy;
            var distance = (dx * dx) + (dy * dy);
            if (distance < nearestDistance || (distance == nearestDistance
                && string.CompareOrdinal(hero.OwnerGuid, nearest?.OwnerGuid) < 0))
            {
                nearest = hero;
                nearestDistance = distance;
            }
        }
        return nearest;
    }

    public void ForgetMob(Mob mob) => this.encounters.Remove(mob.HashlinkPointer);

    private void Hook_Mob_updateThreat(Hook_Mob.orig_updateThreat orig, Mob self)
    {
        if (this.ManagesThreat(self))
        {
            this.UpdateManagedThreat(orig, self);
        }
        else
        {
            orig(self);
            if (!this.IsDisposed)
            {
                this.ValidateCurrentTargets(self);
            }
        }

        if (!this.IsDisposed)
        {
            this.ThreatUpdated?.Invoke(self);
        }
    }

    private void Hook_Mob_setNemesisTarget(Hook_Mob.orig_setNemesisTarget orig, Mob self, Entity? target)
    {
        if (this.IsDisposed || target == null)
        {
            orig(self, target);
            return;
        }
        if (!this.IsInvalidTarget(self, target) && this.AllowNemesisTarget(self, target))
        {
            var previous = this.settingNemesis;
            this.settingNemesis = self.HashlinkPointer;
            try
            {
                orig(self, target);
            }
            finally
            {
                this.settingNemesis = previous;
            }
        }
    }

    private bool ManagesThreat(Mob mob)
        => !this.IsDisposed && this.heroes.NativeHero != null && IsLivingEnemy(mob)
            && this.mobs.TryGetNetId(mob, out _);

    private ThreatEncounter GetEncounter(Mob mob)
    {
        if (!this.encounters.TryGetValue(mob.HashlinkPointer, out var encounter))
        {
            ClearThreatScores(mob);
            encounter = new ThreatEncounter();
            this.encounters.Add(mob.HashlinkPointer, encounter);
        }
        return encounter;
    }

    private void Hook_Mob_addThreat(Hook_Mob.orig_addThreat orig, Mob self, Entity source, double value, Ref<double> max)
    {
        if (!this.ManagesThreat(self))
        {
            orig(self, source, value, max);
            return;
        }

        var pointer = self.HashlinkPointer;
        if (this.detectingThreat != pointer || this.settingNemesis == pointer
            || !this.TryGetTargetHero(self, source, out var target))
        {
            return;
        }

        var encounter = this.GetEncounter(self);
        encounter.LastContactAt = this.clock();
        if ((encounter.Discovered ??= []).Add(target.Hero.HashlinkPointer))
        {
            encounter.MaxLife = encounter.MaxLife > 0 ? encounter.MaxLife : System.Math.Max(1, self.maxLife);
            AddThreatScore(self, target.Hero, FirstSightThreat);
            encounter.NextSelectionAt = 0;
        }
    }

    private void Hook_Mob_reduceThreat(Hook_Mob.orig_reduceThreat orig, Mob self, Entity source, double loss)
    {
        if (this.detectingThreat != self.HashlinkPointer || !this.ManagesThreat(self))
        {
            orig(self, source, loss);
        }
    }

    private void Hook_Mob_setAttackTarget(Hook_Mob.orig_setAttackTarget orig, Mob self, Entity? target)
    {
        var pointer = self.HashlinkPointer;
        if (target != null && this.ManagesThreat(self) && self.aTarget?.HashlinkPointer != target.HashlinkPointer
            && self.hasSkillCharging() && this.TryGetTargetHero(self, self.aTarget, out _))
        {
            return;
        }
        if (target == null || this.detectingThreat != pointer || this.settingNemesis == pointer)
        {
            orig(self, target);
        }
    }

    private void Hook_Mob_clearNemesisTarget(Hook_Mob.orig_clearNemesisTarget orig, Mob self)
    {
        if (!this.ManagesThreat(self) || !this.TryGetTargetHero(self, self.nemesisTarget, out var target))
        {
            orig(self);
            return;
        }
        self.nemesisTarget = null;
        var encounter = this.GetEncounter(self);
        encounter.NextSelectionAt = 0;
        if (!self.hasSkillCharging() && self.aTarget?.HashlinkPointer == target.Hero.HashlinkPointer)
        {
            this.SetSelectedTarget(self, encounter, null, this.clock());
        }
    }

    private void Hook_Taunt_playEffect(Hook_Taunt.orig_playEffect orig, Taunt self)
    {
        var previous = this.applyingTaunt;
        this.applyingTaunt = true;
        try
        {
            orig(self);
        }
        finally
        {
            this.applyingTaunt = previous;
        }
    }

    private bool AllowNemesisTarget(Mob mob, Entity target)
    {
        if (!this.ManagesThreat(mob) || !this.TryGetTargetHero(mob, target, out _))
        {
            return true;
        }

        var encounter = this.GetEncounter(mob);
        var kind = this.applyingTaunt ? Fixation.Taunt : IsBoss(mob) ? Fixation.Script : Fixation.Pursuit;
        if (encounter.FixationKind == Fixation.Script && kind == Fixation.Taunt
            && encounter.FixatedTarget != 0 && mob.nemesisTarget?.HashlinkPointer == encounter.FixatedTarget)
        {
            return false;
        }
        if (kind == Fixation.Pursuit && encounter.BlockedPursuits?.Contains(target.HashlinkPointer) == true)
        {
            if (target is not Hero hero || !CanFight(mob, hero))
            {
                return false;
            }
            encounter.BlockedPursuits.Remove(target.HashlinkPointer);
        }
        if (encounter.FixatedTarget == target.HashlinkPointer && (encounter.FixationKind == kind
            || (kind != Fixation.Taunt && encounter.FixationKind == Fixation.Taunt)))
        {
            return true;
        }

        encounter.FixatedTarget = target.HashlinkPointer;
        encounter.FixationKind = kind;
        encounter.NextSelectionAt = 0;
        return true;
    }

    public void MeasureMobDamage(Mob mob, Entity? source, Action apply)
    {
        if (!this.ManagesThreat(mob))
        {
            apply();
            return;
        }

        var previousLife = mob.life;
        var previousMaxLife = mob.maxLife;
        var sample = new DamageSample(mob.HashlinkPointer, this.activeDamage);
        this.activeDamage = sample;
        try
        {
            apply();
        }
        finally
        {
            this.activeDamage = sample.Previous;
        }

        var lifeLost = previousLife - System.Math.Max(0, mob.life);
        if (lifeLost <= 0)
        {
            return;
        }

        // A native hit can synchronously apply another hit to the same Mob.
        for (var outer = sample.Previous; outer != null; outer = outer.Previous)
        {
            if (outer.Mob == sample.Mob)
            {
                outer.NestedDamage += lifeLost;
                break;
            }
        }

        var damage = lifeLost - sample.NestedDamage;
        if (damage > 0 && !this.IsDisposed && IsLivingEnemy(mob) && this.TryGetTargetHero(mob, source, out var hero))
        {
            var encounter = this.GetEncounter(mob);
            encounter.MaxLife = encounter.MaxLife > 0 ? encounter.MaxLife : System.Math.Max(1, previousMaxLife);
            AddThreatScore(mob, hero.Hero, FullHealthThreat * damage / encounter.MaxLife);
            encounter.LastContactAt = this.clock();
            encounter.NextSelectionAt = 0;
        }
    }

    private void UpdateManagedThreat(Hook_Mob.orig_updateThreat orig, Mob mob)
    {
        var encounter = this.GetEncounter(mob);
        var previousTarget = mob.aTarget;
        var previous = this.detectingThreat;
        this.detectingThreat = mob.HashlinkPointer;
        try
        {
            orig(mob);
        }
        finally
        {
            this.detectingThreat = previous;
        }

        if (!this.IsDisposed && IsLivingEnemy(mob))
        {
            if (previousTarget != null && mob.aTarget == null)
            {
                mob.move?.stop();
                encounter.NextSelectionAt = 0;
            }
            this.ValidateCurrentTargets(mob);
            this.SelectThreatTarget(mob, encounter, this.clock());
        }
    }

    private void SelectThreatTarget(Mob mob, ThreatEncounter encounter, long now)
    {
        if (now < encounter.NextSelectionAt && (mob.nemesisTarget?.HashlinkPointer ?? 0) == encounter.FixatedTarget)
        {
            return;
        }
        encounter.NextSelectionAt = now + TargetCheckIntervalMs;

        var hadFixation = encounter.FixatedTarget != 0;
        // Some native Mob overrides write nemesisTarget directly.
        var fixedTarget = mob.nemesisTarget;
        if (fixedTarget != null && encounter.FixatedTarget != fixedTarget.HashlinkPointer)
        {
            encounter.FixatedTarget = fixedTarget.HashlinkPointer;
            encounter.FixationKind = IsBoss(mob) ? Fixation.Script : Fixation.Pursuit;
        }

        var current = this.TryGetTargetHero(mob, mob.aTarget, out var active) ? active.Hero : null;
        if (current != null && mob.hasSkillCharging())
        {
            return;
        }

        if (this.TryGetTargetHero(mob, fixedTarget, out var locked))
        {
            var keep = encounter.FixationKind switch
            {
                Fixation.Script => IsInBossRoom(mob, locked.Hero),
                Fixation.Taunt => mob.hasAffect(TauntedAffect),
                _ => encounter.BlockedPursuits?.Contains(locked.Hero.HashlinkPointer) != true
                    && HasChaseTime(mob, encounter, locked.Hero, now)
            };
            if (keep)
            {
                this.SetSelectedTarget(mob, encounter, locked.Hero, now);
                return;
            }

            if (encounter.FixationKind == Fixation.Pursuit)
            {
                (encounter.BlockedPursuits ??= []).Add(locked.Hero.HashlinkPointer);
            }
            mob.nemesisTarget = null;
            hadFixation = true;
        }
        else if (fixedTarget != null && !this.IsInvalidTarget(mob, fixedTarget))
        {
            // Native scripts can fixate entities outside the roster of player Heroes.
            return;
        }
        encounter.FixatedTarget = 0;

        var currentCanFight = current != null && CanFight(mob, current);
        var keepCurrent = current != null && !hadFixation && HasChaseTime(encounter, current, currentCanFight, now);
        if (keepCurrent && (!currentCanFight || now < encounter.NextSwitchAt))
        {
            return;
        }

        var best = this.FindThreatTarget(mob, encounter, current, keepCurrent && !hadFixation);
        this.SetSelectedTarget(mob, encounter, best ?? (keepCurrent ? current : null), now);
        if (mob.aTarget == null && encounter.MaxLife > 0 && now - encounter.LastContactAt >= UnreachableDelayMs)
        {
            ClearThreatScores(mob);
            encounter.Discovered?.Clear();
            encounter.MaxLife = 0;
        }
    }

    private Beheaded? FindThreatTarget(Mob mob, ThreatEncounter encounter, Hero? current, bool requireLead)
    {
        var currentScore = current == null ? 0 : FindThreat(mob, current)?.score ?? 0;
        var minimumScore = requireLead ? currentScore + System.Math.Max(MinimumSwitchLead, currentScore * SwitchLeadRatio) : 0;
        ServerHero? best = null;
        var bestScore = double.NegativeInfinity;
        var bestDistance = double.PositiveInfinity;
        var threats = mob.threatList;
        for (var i = 0; i < threats.length; i++)
        {
            var entry = AffectCodec.ToObject<MobThreat>((object?)threats.getDyn(i));
            if (entry == null || !this.TryGetTargetHero(mob, entry.e, out var candidate) || !CanFight(mob, candidate.Hero))
            {
                continue;
            }

            encounter.BlockedPursuits?.Remove(candidate.Hero.HashlinkPointer);
            var score = entry.score;
            if (score < minimumScore || score < bestScore)
            {
                continue;
            }

            var distance = DistanceSquared(mob, candidate.Hero);
            if (best == null || score > bestScore || distance < bestDistance || (distance == bestDistance
                && string.CompareOrdinal(candidate.OwnerGuid, best.OwnerGuid) < 0))
            {
                best = candidate;
                bestScore = score;
                bestDistance = distance;
            }
        }
        return best?.Hero;
    }

    private void SetSelectedTarget(Mob mob, ThreatEncounter encounter, Hero? target, long now)
    {
        if (mob.aTarget?.HashlinkPointer == target?.HashlinkPointer)
        {
            return;
        }

        encounter.NextSwitchAt = now + SwitchDelayMs;
        encounter.UnreachableTarget = 0;
        encounter.UnreachableSince = null;
        this.SelectingTarget?.Invoke(mob, target);
        mob.move?.stop();
        mob.setAttackTarget(target);
    }

    private static bool HasChaseTime(Mob mob, ThreatEncounter encounter, Hero target, long now)
        => HasChaseTime(encounter, target, CanFight(mob, target), now);

    private static bool HasChaseTime(ThreatEncounter encounter, Hero target, bool canFight, long now)
    {
        if (canFight)
        {
            encounter.UnreachableTarget = 0;
            encounter.UnreachableSince = null;
            return true;
        }
        if (encounter.UnreachableTarget != target.HashlinkPointer)
        {
            encounter.UnreachableTarget = target.HashlinkPointer;
            encounter.UnreachableSince = now;
        }
        return now - encounter.UnreachableSince.GetValueOrDefault(now) < UnreachableDelayMs;
    }

    private static bool CanFight(Mob mob, Hero target)
    {
        if (!target.canBeDetected())
        {
            return false;
        }
        if (IsBoss(mob))
        {
            return IsInBossRoom(mob, target);
        }

        var chaseRange = mob.threatDistanceAttack;
        var movement = mob.move;
        if (DistanceSquared(mob, target) <= chaseRange * chaseRange
            && (movement is not MvWalk || mob.moveWalkSpeed > 0)
            && movement?.canGoto(target.cx, target.cy) == true)
        {
            return true;
        }

        var oldSkills = mob.oldSkills;
        for (var i = 0; oldSkills != null && i < oldSkills.length; i++)
        {
            if (AffectCodec.ToObject<OldMobSkill>((object?)oldSkills.getDyn(i)) is { destroyed: false } skill
                && skill.getTouchingAreaFor(target) != null)
            {
                return true;
            }
        }
        var skills = mob.skills;
        for (var i = 0; skills != null && i < skills.length; i++)
        {
            if (AffectCodec.ToObject<MobSkill>((object?)skills.getDyn(i)) is { destroyed: false } skill
                && skill.getTouchingAreaFor(target, default) != null)
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsBoss(Mob mob) => mob is Boss or HandBase;

    private static bool IsInBossRoom(Mob mob, Entity target)
    {
        var room = GetBossRoom(mob);
        return room == null || mob._level?.map?.getRoomAt(target.cx, target.cy)?.HashlinkPointer == room.HashlinkPointer;
    }

    private static dc.level.Room? GetBossRoom(Mob mob)
        => (mob is HandBase hand ? hand.giant : mob as Boss)?.bossRoom;

    private static double DistanceSquared(Entity left, Entity right)
    {
        var dx = left.cx + left.xr - right.cx - right.xr;
        var dy = left.cy + left.yr - right.cy - right.yr;
        return (dx * dx) + (dy * dy);
    }

    private static MobThreat? FindThreat(Mob mob, Entity target)
    {
        var threats = mob.threatList;
        for (var i = 0; i < threats.length; i++)
        {
            var entry = AffectCodec.ToObject<MobThreat>((object?)threats.getDyn(i));
            if (entry != null && entry.e?.HashlinkPointer == target.HashlinkPointer)
            {
                return entry;
            }
        }
        return null;
    }

    private static void AddThreatScore(Mob mob, Entity target, double score)
    {
        var threat = FindThreat(mob, target);
        if (threat != null)
        {
            threat.score += score;
        }
        else
        {
            mob.threatList.push(new MobThreat(target, score, double.MaxValue));
        }
    }

    private static void ClearThreatScores(Mob mob)
    {
        var threats = mob.threatList;
        while (threats.length != 0)
        {
            threats.pop();
        }
    }

    private bool IsInvalidTarget(Mob mob, Entity target)
    {
        if (this.heroes.TryGet(target, out var hero))
        {
            return !this.IsValidTarget(mob, hero);
        }

        // Before world initialization there are no registered Ghosts to shadow game.hero.
        var nativeHero = this.heroes.NativeHero ?? this.gameProvider()?.hero;
        return target.destroyed || target.HashlinkPointer == nativeHero?.HashlinkPointer;
    }

    private void ValidateCurrentTargets(Mob mob)
    {
        if (!IsLivingEnemy(mob))
        {
            return;
        }

        var locked = mob.nemesisTarget;
        if (locked != null && this.IsInvalidTarget(mob, locked))
        {
            this.RemoveTarget(mob, locked);
        }
        var current = mob.destroyed ? null : mob.aTarget;
        if (current != null && this.IsInvalidTarget(mob, current))
        {
            this.RemoveTarget(mob, current);
        }
    }

    private void OnCombatTargetInvalidated(Hero target)
    {
        var level = target._level;
        foreach (var entry in this.mobs.Entries.ToArray())
        {
            if (this.IsDisposed)
            {
                return;
            }
            if (entry.Native is Mob mob && IsLivingEnemy(mob)
                && (level == null || mob._level.HashlinkPointer == level.HashlinkPointer))
            {
                this.RemoveTarget(mob, target);
            }
        }
    }

    private static bool IsLivingEnemy(Mob mob)
    {
        if (mob.destroyed || mob.life <= 0)
        {
            return false;
        }
        var team = mob._team;
        return team != null && team.HashlinkPointer == mob._level?.teamMob?.HashlinkPointer;
    }

    private void RemoveTarget(Mob mob, Entity target)
    {
        var pointer = target.HashlinkPointer;
        var wasCurrent = mob.aTarget?.HashlinkPointer == pointer;
        if (this.encounters.TryGetValue(mob.HashlinkPointer, out var encounter))
        {
            encounter.NextSelectionAt = 0;
            if (wasCurrent)
            {
                mob.move?.stop();
            }
        }
        if (mob.nemesisTarget?.HashlinkPointer == pointer)
        {
            // Native clearNemesisTarget also clears an unrelated aTarget.
            mob.nemesisTarget = null;
        }
        mob.removeAllThreatFor(target);
        if (!mob.destroyed && mob.aTarget?.HashlinkPointer == pointer)
        {
            mob.setAttackTarget(null);
        }
    }

    protected override void OnTick(long nowMs)
    {
        if (nowMs < this.nextTargetCheckMs)
        {
            return;
        }
        this.nextTargetCheckMs = nowMs + TargetCheckIntervalMs;
        foreach (var entry in this.mobs.Entries.ToArray())
        {
            if (this.IsDisposed)
            {
                return;
            }
            if (entry.Native is Mob mob)
            {
                this.ValidateCurrentTargets(mob);
            }
        }
    }

    protected override void OnBeginEpoch(int epoch)
    {
        this.nextTargetCheckMs = 0;
        this.encounters.Clear();
    }

    protected override void MyDispose()
    {
        this.hooks.Dispose();
        this.encounters.Clear();
    }
}
