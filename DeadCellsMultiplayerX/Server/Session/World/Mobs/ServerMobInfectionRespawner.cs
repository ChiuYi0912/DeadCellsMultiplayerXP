namespace DeadCellsMultiplayerX.Server.Session.World.Mobs;

using System.Runtime.CompilerServices;
using dc;
using dc.en;
using dc.pr;
using dc.pr.infection;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Heroes;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Server.Session.World.Heroes;
using HaxeProxy.Runtime;
using Serilog;
using LevelMob = dc.level.Mob;

internal sealed class ServerMobInfectionRespawner : IDisposable
{
    private readonly ServerHeroRoster heroes;
    private readonly Func<long> clock;
    private readonly ServerMobs mobs;
    private readonly HookGroup hooks = new();
    private const int MaxQueuedReplacements = 256;
    private const long RetryMs = 1_000;
    private static readonly ILogger Logger = Log.ForContext<ServerMobInfectionRespawner>();
    private readonly ConditionalWeakTable<Infection, ReplacementQueue> queues = [];
    private SpawnAttempt? pending;

    private sealed class ReplacementQueue
    {
        public readonly Queue<(uint NetId, Level Level)> Reports = [];
        public readonly Dictionary<uint, bool> ConfirmedDeaths = [];
        public string? LastRecipient { get; set; }
        public long RetryAtMs { get; set; }

        public void RemoveHead() => this.ConfirmedDeaths.Remove(this.Reports.Dequeue().NetId);
    }

    private sealed class SpawnAttempt(Level level, int cx, int cy)
    {
        public Level Level { get; } = level;
        public int Cx { get; } = cx;
        public int Cy { get; } = cy;
        public bool Started { get; set; }
        public Mob? Mob { get; set; }
        public LevelMob? Descriptor { get; set; }
    }

    internal ServerMobInfectionRespawner(ServerHeroRoster heroes, Func<long> clock, ServerMobs mobs)
    {
        this.heroes = heroes;
        this.clock = clock;
        this.mobs = mobs;
        this.hooks.Subscribe(
            () => Hook_Infection.update += this.Hook_Infection_update,
            () => Hook_Infection.update -= this.Hook_Infection_update);
        this.hooks.Subscribe(
            () => Hook__Mob.create += this.Hook__Mob_create,
            () => Hook__Mob.create -= this.Hook__Mob_create
        );
        this.hooks.Subscribe(
            () => Hook_Mob.dropLoot += this.Hook_Mob_dropLoot,
            () => Hook_Mob.dropLoot -= this.Hook_Mob_dropLoot
        );
    }

    public bool Enqueue(uint netId, Level level, bool confirmedDeath = false)
    {
        if (level.game?.infection is not { destroyed: false } infection)
        {
            return false;
        }

        var queue = this.queues.GetOrCreateValue(infection);
        if (queue.ConfirmedDeaths.TryGetValue(netId, out var wasConfirmed))
        {
            var confirmedDeathAndNotWasConfirmed = confirmedDeath && !wasConfirmed;
            if (confirmedDeathAndNotWasConfirmed)
            {
                queue.ConfirmedDeaths[netId] = true;
            }
            return true;
        }
        var reportsCountAtLeastMaxQueuedReplacements = queue.Reports.Count >= MaxQueuedReplacements;
        if (reportsCountAtLeastMaxQueuedReplacements)
        {
            return false;
        }
        queue.ConfirmedDeaths.Add(netId, confirmedDeath);
        queue.Reports.Enqueue((netId, level));
        return true;
    }

    public void Dispose()
    {
        this.hooks.Dispose();
        this.queues.Clear();
    }

    private void Hook_Infection_update(Hook_Infection.orig_update orig, Infection infection)
    {
        orig(infection);
        var hasPending = this.pending != null;
        if (hasPending || infection.destroyed || !this.queues.TryGetValue(infection, out var queue)
            || queue.Reports.Count == 0 || infection.game is not { paused: false } game || game.hasCinematic())
        {
            return;
        }

        var now = this.clock();
        var nowBelowRetryAtMs = now < queue.RetryAtMs;
        if (nowBelowRetryAtMs)
        {
            return;
        }
        while (queue.Reports.TryPeek(out var report))
        {
            var getSubLevelIndexIsNegative = report.Level.GetSubLevelIndex(game) < 0;
            if (getSubLevelIndexIsNegative)
            {
                queue.RemoveHead();
                continue;
            }

            Mob? original = null;
            var shouldRemoveHead = !queue.ConfirmedDeaths[report.NetId]
                && (!this.mobs.TryGet(report.NetId, out original) || original.destroyed || original.onDieDone
                    || original.life <= 0 || !ReferenceEquals(original._level, report.Level));
            if (shouldRemoveHead)
            {
                queue.RemoveHead();
                continue;
            }

            if (!this.TryDistribute(infection, game, queue, report.NetId, original))
            {
                queue.RetryAtMs = now + RetryMs;
            }
            return;
        }
    }

    private bool TryDistribute(Infection infection, Game game, ReplacementQueue queue, uint netId, Mob? original)
    {
        var rule = FindSpawnRule(infection);
        if (rule == null)
        {
            return false;
        }

        var last = queue.LastRecipient;
        var recipients = this.heroes.Heroes
            .Where(static actor => actor.IsAlive && !actor.IsDead && actor.Hero.life > 0)
            .OrderBy(actor => string.CompareOrdinal(actor.OwnerGuid, last) <= 0)
            .ThenBy(static actor => actor.OwnerGuid, StringComparer.Ordinal)
            .ToArray();
        foreach (var recipient in recipients)
        {
            var shouldRemoveHeadNow = recipient.IsAlive && this.TrySpawnReplacement(rule, game, recipient, netId, original);
            if (shouldRemoveHeadNow)
            {
                queue.LastRecipient = recipient.OwnerGuid;
                queue.RemoveHead();
                return true;
            }
        }
        return false;
    }

    private bool TrySpawnReplacement(MoreMobs rule, Game game, ServerHero recipient, uint oldNetId, Mob? original)
    {
        var target = recipient.Hero;
        var level = target._level;
        var isDead = target.life <= 0;
        if (isDead || level == null || level.GetSubLevelIndex(game) < 0)
        {
            return false;
        }

        SpawnAttempt? attempt = null;
        var committed = false;
        try
        {
            using (HeroContextScope.Enter(game, target, centerViewportOnHero: true))
            {
                var previousLevel = game.curLevel;
                try
                {
                    // The native rule reads Game.curLevel and the recipient's viewport while picking a spot.
                    game.curLevel = level;
                    var pos = rule.findMobSpawningSpot(target);
                    if (pos == null)
                    {
                        return false;
                    }
                    attempt = new SpawnAttempt(level, pos.cx, pos.cy);
                    this.pending = attempt;
                    rule.spawnMobAtPos(pos);
                }
                finally
                {
                    this.pending = null;
                    game.curLevel = previousLevel;
                }
            }

            if (attempt.Mob is not { destroyed: false, life: > 0 } replacement)
            {
                return false;
            }

            var descriptorIsMissingOrNotLevelMatchesLevel = attempt.Descriptor == null
                || !ReferenceEquals(replacement._level, level);
            if (descriptorIsMissingOrNotLevelMatchesLevel)
            {
                return false;
            }
            var hasOriginalAndEntities = original != null && (!this.mobs.TryGet(oldNetId, out var current) || !ReferenceEquals(current, original)
                || original.destroyed || original.onDieDone || original.life <= 0);
            if (hasOriginalAndEntities)
            {
                return false;
            }

            var newNetId = this.mobs.Register(replacement, attempt.Descriptor, level);
            if (original != null)
            {
                original.destroy();
                if (!original.destroyed)
                {
                    return false;
                }
            }
            committed = true;
            if (original != null)
            {
                this.mobs.RemoveMob(original, EntityDespawnReason.Replaced);
            }
            Logger.Information("Infection replaced mob {OldNetId} with {NewNetId} near client {OwnerGuid}",
                oldNetId, newNetId, recipient.OwnerGuid);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Infection replacement failed for mob {MobNetId}", oldNetId);
            return false;
        }
        finally
        {
            if (!committed && attempt?.Mob is { destroyed: false } incomplete)
            {
                incomplete.destroy();
                this.mobs.RemoveMob(incomplete, EntityDespawnReason.Removed);
            }
        }
    }

    private static MoreMobs? FindSpawnRule(Infection infection)
    {
        var destroyedOrMobDeckADoesNotMatch = infection.destroyed || infection.mobDeck?.a?.array is not { length: > 0 };
        if (destroyedOrMobDeckADoesNotMatch)
        {
            return null;
        }
        var rules = infection.children;
        if (rules == null)
        {
            return null;
        }

        for (var i = 0; i < rules.length; i++)
        {
            if (HashlinkValues.ToObject<MoreMobs>((object?)rules.getDyn(i)) is { destroyed: false } rule)
            {
                return rule;
            }
        }
        return null;
    }

    private Mob Hook__Mob_create(Hook__Mob.orig_create orig, String kind, Level level, int cx, int cy,
        int dmgTier, Ref<int> lifeTier)
    {
        if (this.pending is not { Started: false } attempt)
        {
            return orig(kind, level, cx, cy, dmgTier, lifeTier);
        }

        var isRespawnAtDifferentLocation = !ReferenceEquals(attempt.Level, level)
            || attempt.Cx != cx || attempt.Cy != cy;
        if (isRespawnAtDifferentLocation)
        {
            return orig(kind, level, cx, cy, dmgTier, lifeTier);
        }

        attempt.Started = true;
        var mob = orig(kind, level, cx, cy, dmgTier, lifeTier);
        if (mob == null)
        {
            return mob!;
        }

        attempt.Mob = mob;
        this.mobs.SuppressDrops(mob);
        mob.loots?.resize(0);
        mob.flawlessLoots?.resize(0);
        attempt.Descriptor = new LevelMob(kind, cx, cy, dmgTier,
            lifeTier.IsNull ? level.map.mobLifeTier : lifeTier.value, false);
        return mob;
    }

    private void Hook_Mob_dropLoot(Hook_Mob.orig_dropLoot orig, Mob mob)
    {
        if (!this.mobs.DropsSuppressed(mob))
        {
            orig(mob);
        }
    }
}
