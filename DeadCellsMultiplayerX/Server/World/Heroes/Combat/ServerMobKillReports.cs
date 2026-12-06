namespace DeadCellsMultiplayerX.Server.World.Heroes.Combat;

using dc;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Server.World.Heroes.Actions;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;

/// <summary>Settles local death predictions against the server's native Mob state.</summary>
internal sealed class ServerMobKillReports(ServerEntityRegistry entities, ServerHeroManager heroes, ServerActorState events)
{
    private const int MaxActions = 4096;
    private const int MaxReports = 256;
    private const long ActionRetentionMs = 120_000;
    private const long ReportTimeoutMs = 13_000;
    private const long ImpactGraceMs = 200;

    private readonly Dictionary<(ServerHero Actor, int Generation, long ActionId), Attack> actions = [];
    private readonly Dictionary<(ServerHero Actor, int Generation, long ActionId, uint NetId), Report> reports = [];

    internal sealed class Attack(long clientTimeMs, long expiresAtMs)
    {
        private const int MaxProjectiles = 32;
        private List<Entity>? projectiles;

        public long ClientTimeMs { get; } = clientTimeMs;
        public long ExpiresAtMs { get; } = expiresAtMs;
        public long? ExecutedAtMs { get; private set; }
        public bool Rejected { get; set; }

        public void Executed(long nowMs) => this.ExecutedAtMs ??= nowMs;

        public void Interrupt()
        {
            if (this.ExecutedAtMs == null)
            {
                this.Rejected = true;
            }
        }

        public void TrackProjectile(Entity entity)
        {
            (this.projectiles ??= []).Add(entity);
            if (this.projectiles.Count > MaxProjectiles)
            {
                this.projectiles.RemoveAt(0);
            }
        }

        private bool HasLiveProjectiles()
        {
            this.projectiles?.RemoveAll(static entity => entity.destroyed || entity._level == null);
            return this.projectiles is { Count: > 0 };
        }

        public bool CanRestore(long hitAtMs, long receivedAtMs, long nowMs)
        {
            if (this.Rejected)
            {
                return true;
            }
            if (this.ExecutedAtMs is not long executed)
            {
                return false;
            }

            // Rebase the client's release-to-impact interval on the server's actual native release.
            var flightMs = (long)System.Math.Clamp((double)hitAtMs - this.ClientTimeMs, 0, ActionRetentionMs);
            return nowMs >= System.Math.Max(executed + flightMs, receivedAtMs) + ImpactGraceMs
                && !this.HasLiveProjectiles();
        }
    }

    private sealed record Report(Level Level, HeroCommandMessage Command, long ReceivedAtMs);

    public Attack? TrackAction(ServerHero actor, HeroCommandMessage command, long nowMs)
    {
        if (command.ActionId <= 0 || this.actions.Count >= MaxActions
            || command.TypeId is not (HeroMessageIds.WeaponExecute or HeroMessageIds.BowRelease or HeroMessageIds.SkillUse))
        {
            return null;
        }

        var attack = new Attack(command.ClientTimeMs, nowMs + ActionRetentionMs);
        return this.actions.TryAdd((actor, command.HeroGeneration, command.ActionId), attack) ? attack : null;
    }

    public bool Receive(ServerHero actor, Level level, HeroCommandMessage command, MobKillReportData data, long nowMs)
    {
        if (command.ActionId <= 0 || data.MobNetId == 0
            || (entities.TryGet(data.MobNetId, out var entry)
                && (entry.Native is not dc.en.Mob mob || !ReferenceEquals(mob._level, level))))
        {
            return false;
        }

        var key = (actor, command.HeroGeneration, command.ActionId, data.MobNetId);
        if (this.reports.ContainsKey(key))
        {
            return true;
        }
        if (this.reports.Count >= MaxReports)
        {
            return false;
        }
        this.reports.Add(key, new(level, command, nowMs));
        return true;
    }

    public void Tick(long nowMs)
    {
        foreach (var (key, attack) in this.actions)
        {
            if (nowMs >= attack.ExpiresAtMs)
            {
                this.actions.Remove(key);
            }
        }

        foreach (var (key, report) in this.reports)
        {
            var guid = key.Actor.OwnerGuid;
            if (!heroes.TryGet(guid, out var actor) || !ReferenceEquals(actor, key.Actor))
            {
                this.reports.Remove(key);
                continue;
            }

            var alive = this.IsAlive(key.NetId, report.Level);
            if (alive && nowMs - report.ReceivedAtMs < ReportTimeoutMs
                && !(this.actions.TryGetValue((actor, key.Generation, key.ActionId), out var attack)
                    && attack.CanRestore(report.Command.ClientTimeMs, report.ReceivedAtMs, nowMs)))
            {
                continue;
            }
            this.reports.Remove(key);
            this.Publish(guid, report.Command, key.NetId, alive, nowMs);
        }
    }

    private bool IsAlive(uint netId, Level level)
        => entities.TryGetMob(netId, out var mob) && !mob.destroyed && !mob.onDieDone
            && mob.life > 0 && ReferenceEquals(mob._level, level);

    private void Publish(string guid, HeroCommandMessage command, uint netId, bool restore, long nowMs)
        => events.RecordEvent(events.CreateEvent(guid, command.CommandId, nowMs, command.LevelId,
            command.SubLevelIndex, command.HeroGeneration, new MobKillResultData(netId, command.ActionId, restore)));

    public void Clear()
    {
        this.actions.Clear();
        this.reports.Clear();
    }
}
