namespace DeadCellsMultiplayerX.Server.Session.World.Heroes.Combat;

using dc;
using DeadCellsMultiplayerX.Contracts.Entities;
using dc.en;
using dc.pr;
using dc.tool;
using dc.tool.atk;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Gameplay.Heroes;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using DeadCellsMultiplayerX.Server.Session.World.Mobs;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Entities;
using Serilog;

/// <summary>Applies reported hits and queues unresolved kills for Infection.</summary>
internal sealed class ServerMobKillReports(ServerEntityRegistry entities, ServerMobs mobs)
{
    private static readonly ILogger Logger = Log.ForContext<ServerMobKillReports>();
    private const int MaxActions = 4096;
    private const int MaxReports = 256;
    private const long ActionRetentionMs = 120_000;
    private const long MinimumWaitMs = 30_000;
    private const long AttackTimeoutMs = 60_000;
    private const long ImpactGraceMs = 1_000;

    private readonly Dictionary<(ServerHero Actor, int Generation, long ActionId), Attack> actions = [];
    private readonly Dictionary<(ServerHero Actor, int Generation, long ActionId, uint NetId), Report> reports = [];
    private readonly Dictionary<uint, Level> pendingConfirmedReplacements = [];

    internal sealed class Attack(ServerHero actor, long clientTimeMs, long expiresAtMs)
    {
        private const int MaxProjectiles = 32;
        private List<Entity>? projectiles;
        private long? executedAtMs;
        private bool interrupted;

        public ServerHero Actor { get; } = actor;
        public long ExpiresAtMs { get; } = expiresAtMs;
        public HeroRejection? ReplayResult { get; set; }
        public InventItem? SourceItem { get; set; }
        public bool CanApplyReportedDamage => this.SourceItem != null
            && this.ReplayResult is HeroRejection.None or HeroRejection.NotReady;

        public void Executed(long nowMs) => this.executedAtMs ??= nowMs;

        public void Interrupt()
        {
            var executedAtMsIsMissing = this.executedAtMs == null;
            if (executedAtMsIsMissing)
            {
                this.interrupted = true;
            }
        }

        public void TrackProjectile(Entity entity)
        {
            (this.projectiles ??= []).Add(entity);
            var projectilesCountExceedsMaxProjectiles = this.projectiles.Count > MaxProjectiles;
            if (projectilesCountExceedsMaxProjectiles)
            {
                this.projectiles.RemoveAt(0);
            }
        }

        private bool HasLiveProjectiles()
        {
            this.projectiles?.RemoveAll(static entity => entity.destroyed || entity._level == null);
            return this.projectiles is { Count: > 0 };
        }

        public bool HasSettled(long hitAtMs, long receivedAtMs, long nowMs)
        {
            var interruptedOrReplayResultMatchesRange = this.interrupted || this.ReplayResult is not (null or HeroRejection.None);
            if (interruptedOrReplayResultMatchesRange)
            {
                return true;
            }
            if (this.executedAtMs is not long executed)
            {
                return false;
            }

            // Rebase the client's release-to-impact interval on the server's actual native release.
            var flightMs = (long)System.Math.Clamp((double)hitAtMs - clientTimeMs, 0, AttackTimeoutMs);
            return nowMs >= System.Math.Max(executed + flightMs, receivedAtMs) + ImpactGraceMs
                && !this.HasLiveProjectiles();
        }
    }

    private sealed record Report(Level Level, Attack Attack, long HitAtMs, long ReceivedAtMs);

    public Attack? TrackAction(ServerHero actor, HeroCommandMessage command, long nowMs)
    {
        var cannotTrackAction = command.ActionId <= 0 || this.actions.Count >= MaxActions
            || command.TypeId is not (HeroMessageIds.WeaponExecute or HeroMessageIds.BowRelease or HeroMessageIds.SkillUse);
        if (cannotTrackAction)
        {
            return null;
        }

        var attack = new Attack(actor, command.ClientTimeMs, nowMs + ActionRetentionMs);
        return this.actions.TryAdd((actor, command.HeroGeneration, command.ActionId), attack) ? attack : null;
    }

    public bool ReceiveDamage(ServerHero actor, Level level, HeroCommandMessage command, MobDamageReportData data, long nowMs)
    {
        var mobNetIdIsZero = data.MobNetId == 0;
        if (mobNetIdIsZero || data.Damage <= 0
            || !this.actions.TryGetValue((actor, command.HeroGeneration, command.ActionId), out var attack)
            || !attack.CanApplyReportedDamage || nowMs >= attack.ExpiresAtMs)
        {
            return false;
        }
        if (!entities.TryGet(data.MobNetId, out var entry))
        {
            return true;
        }
        if (entry.Native is not Mob mob)
        {
            return false;
        }

        var isNotSupportedTargetOrNotLevelMatchesLevel = !MobDamage.IsSupportedTarget(mob) || !ReferenceEquals(mob._level, level);
        if (isNotSupportedTargetOrNotLevelMatchesLevel)
        {
            return false;
        }
        if (!IsAlive(mob))
        {
            return true;
        }

        var hero = actor.Hero;
        var game = level.game;
        if (hero.destroyed || !ReferenceEquals(hero._level, level) || game == null)
        {
            return false;
        }

        using var scope = HeroContextScope.Enter(game, hero);
        var previousLevel = game.curLevel;
        try
        {
            game.curLevel = level;
            mobs.Targeting.MeasureMobDamage(mob, hero, () => ApplyDamage(mob, hero, attack.SourceItem, data));
        }
        finally
        {
            if (ReferenceEquals(game.curLevel, level))
            {
                game.curLevel = previousLevel;
            }
            var onDieDoneOrDestroyed = mob.onDieDone || mob.destroyed;
            if (onDieDoneOrDestroyed)
            {
                mobs.RemoveMob(mob, EntityDespawnReason.Killed);
                Logger.Information("Mob death settled from client damage: mob={MobNetId} action={ActionId}",
                    data.MobNetId, command.ActionId);
            }
        }
        return true;
    }

    private static void ApplyDamage(Mob mob, Hero attacker, InventItem? sourceItem, MobDamageReportData report)
    {
        var previousLife = mob.life;
        var damage = System.Math.Min(previousLife, report.Damage);
        var hit = new AttackData().init(attacker, (double)damage);
        hit.sourceItem = sourceItem;
        hit.lastHitTarget = mob;
        hit.dmgType = report.PhysicalAffect ? new DamageType.PhysicalAffect() : new DamageType.Physical();
        hit.hitResult = report.Critical ? new HitResult.Critical() : new HitResult.Normal();
        hit.rawFinalDmg = damage;
        hit.finalDmg = damage;
        hit.inflictedDmg = damage;
        mob.lastAtkData = hit;
        mob.lastHitHero = attacker;
        mob.life = previousLife - damage;

        try
        {
            mob.beforeTryToPreventDeath(hit, previousLife);
            var isDead = mob.life <= 0;
            if (isDead)
            {
                mob.tryToPreventDeath(hit, previousLife);
            }
            mob.onDamage(hit);
        }
        finally
        {
            var lifeIsNonpositiveAndNotDestroyed = mob.life <= 0 && !mob.onDieDone && !mob.destroyed;
            if (lifeIsNonpositiveAndNotDestroyed)
            {
                MobDeath.InvokeNativeDeath(mob);
            }
        }
    }

    public bool Receive(ServerHero actor, Level level, HeroCommandMessage command, MobKillReportData data, long nowMs)
    {
        var mobNetIdIsZeroOrActionIdIsNegative = data.MobNetId == 0 || command.ActionId < 0;
        if (mobNetIdIsZeroOrActionIdIsNegative)
        {
            return false;
        }
        if (!entities.TryGet(data.MobNetId, out var entry))
        {
            return true;
        }
        if (entry.Native is not Mob mob)
        {
            return false;
        }

        var isNotSupportedTargetOrNotLevelMatchesLevelNow = !MobDamage.IsSupportedTarget(mob) || !ReferenceEquals(mob._level, level);
        if (isNotSupportedTargetOrNotLevelMatchesLevelNow)
        {
            return false;
        }
        var destroyedOrOnDieDone = mob.destroyed || mob.onDieDone;
        if (destroyedOrOnDieDone)
        {
            if (mob.onDieDone)
            {
                mobs.RemoveMob(mob, EntityDespawnReason.Killed);
            }
            return true;
        }

        if (!this.actions.TryGetValue((actor, command.HeroGeneration, command.ActionId), out var attack)
            || nowMs >= attack.ExpiresAtMs)
        {
            return this.ConfirmUnassociatedKill(actor, level, mob, data.MobNetId, command.ActionId);
        }
        var lifeIsNonpositiveAtThisPoint = mob.life <= 0;
        if (lifeIsNonpositiveAtThisPoint)
        {
            return true;
        }

        var key = (actor, command.HeroGeneration, command.ActionId, data.MobNetId);
        if (this.reports.ContainsKey(key))
        {
            return true;
        }
        var reportsCountAtLeastMaxReports = this.reports.Count >= MaxReports;
        if (reportsCountAtLeastMaxReports)
        {
            return false;
        }
        this.reports.Add(key, new(level, attack, command.ClientTimeMs, nowMs));
        Logger.Information("Client mob kill pending: mob={MobNetId} action={ActionId} serverLife={Life} replay={ReplayResult}",
            data.MobNetId, command.ActionId, mob.life, attack.ReplayResult);
        return true;
    }

    private bool ConfirmUnassociatedKill(ServerHero actor, Level level, Mob mob, uint netId, long actionId)
    {
        var game = level.game;
        if (game == null)
        {
            return false;
        }

        var hero = actor.Hero;
        using var scope = HeroContextScope.Enter(game, hero.destroyed ? null : hero);
        var previousLevel = game.curLevel;
        mobs.SuppressDrops(mob);
        try
        {
            game.curLevel = level;
            mob.life = 0;
            MobDeath.InvokeNativeDeath(mob);
        }
        finally
        {
            try
            {
                // Publish Killed before any fallback disposal can unregister the original.
                mobs.RemoveMob(mob, EntityDespawnReason.Killed);
                var notOnDieDoneAndNotDestroyedNow = !mob.onDieDone && !mob.destroyed;
                if (notOnDieDoneAndNotDestroyedNow)
                {
                    mob.destroy();
                }
            }
            finally
            {
                if (ReferenceEquals(game.curLevel, level))
                {
                    game.curLevel = previousLevel;
                }
                if (!mobs.InfectionRespawner.Enqueue(netId, level, confirmedDeath: true))
                {
                    this.pendingConfirmedReplacements[netId] = level;
                }
                Logger.Debug("Client mob kill confirmed without a server attack: mob={MobNetId} action={ActionId}",
                    netId, actionId);
            }
        }
        return true;
    }

    public void Tick(long nowMs)
    {
        foreach (var (netId, level) in this.pendingConfirmedReplacements)
        {
            var game = level.game;
            var shouldRemove = game == null || level.GetSubLevelIndex(game) < 0
                || mobs.InfectionRespawner.Enqueue(netId, level, confirmedDeath: true);
            if (shouldRemove)
            {
                this.pendingConfirmedReplacements.Remove(netId);
            }
        }

        foreach (var (key, attack) in this.actions)
        {
            var nowMsAtLeastExpiresAtMsNow = nowMs >= attack.ExpiresAtMs;
            if (nowMsAtLeastExpiresAtMsNow)
            {
                this.actions.Remove(key);
            }
        }

        foreach (var (key, report) in this.reports)
        {
            var shouldRemoveNow = !mobs.TryGet(key.NetId, out var mob) || !IsAlive(mob)
                || !ReferenceEquals(mob._level, report.Level);
            if (shouldRemoveNow)
            {
                this.reports.Remove(key);
                continue;
            }

            var elapsed = nowMs - report.ReceivedAtMs;
            var elapsedBelowMinimumWaitMsOrElapsed = elapsed < MinimumWaitMs || (elapsed < AttackTimeoutMs
                && !report.Attack.HasSettled(report.HitAtMs, report.ReceivedAtMs, nowMs));
            if (elapsedBelowMinimumWaitMsOrElapsed)
            {
                continue;
            }

            if (mobs.InfectionRespawner.Enqueue(key.NetId, report.Level))
            {
                this.reports.Remove(key);
                Logger.Information("Client mob kill sent to Infection: mob={MobNetId} action={ActionId} serverLife={Life}",
                    key.NetId, key.ActionId, mob.life);
            }
        }
    }

    private static bool IsAlive(Mob mob) => !mob.destroyed && !mob.onDieDone && mob.life > 0;

    public void Clear()
    {
        this.actions.Clear();
        this.reports.Clear();
        this.pendingConfirmedReplacements.Clear();
    }
}
