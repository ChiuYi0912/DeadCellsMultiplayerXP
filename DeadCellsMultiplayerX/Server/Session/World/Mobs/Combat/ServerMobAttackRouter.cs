namespace DeadCellsMultiplayerX.Server.Session.World.Mobs.Combat;

using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.MobBehavior;
using DeadCellsMultiplayerX.Server.Session.World.Mobs;

/// <summary>Publishes native Mob actions and correlates results from the players they reached.</summary>
internal sealed class ServerMobAttackRouter(ServerMobEventOutbox events)
{
    private const long RESULT_WINDOW_MS = 30_000;

    private readonly Dictionary<uint, long> active = [];
    private readonly Dictionary<long, Attack> history = [];
    private readonly Queue<long> recorded = new();
    private long nextActionId;

    private sealed class Attack(MobModifierEvent started)
    {
        public MobModifierEvent Started { get; } = started;
        public Dictionary<string, int> PlayerHits { get; } = [with(StringComparer.Ordinal)];
    }

    public void SubmitSkill(MobModifierEvent evt)
    {
        var netIdIsZero = evt.NetId == 0;
        if (netIdIsZero)
        {
            return;
        }

        evt.ActionId = ++this.nextActionId;
        var kindMatchesActionStarted = evt.Kind == MobModifierEventKind.ActionStarted;
        if (kindMatchesActionStarted)
        {
            this.active[evt.NetId] = evt.ActionId;
            this.history.Add(evt.ActionId, new Attack(evt));
            this.recorded.Enqueue(evt.ActionId);
        }
        events.Enqueue(evt);
    }

    public void ExpireResults(long nowMs)
    {
        while (this.recorded.TryPeek(out var id))
        {
            var started = this.history[id].Started;
            var nowMsDifferenceAtMostResultWindowMs = nowMs - started.ServerTimeMs <= RESULT_WINDOW_MS;
            if (nowMsDifferenceAtMostResultWindowMs)
            {
                return;
            }

            this.recorded.Dequeue();
            this.history.Remove(id);
            if (this.IsCurrent(started))
            {
                this.active.Remove(started.NetId);
            }
        }
    }

    public void Clear()
    {
        this.active.Clear();
        this.history.Clear();
        this.recorded.Clear();
        this.nextActionId = 0;
    }

    public void Remove(uint netId) => this.active.Remove(netId);

    public bool IsCurrent(MobModifierEvent action) => this.active.GetValueOrDefault(action.NetId) == action.ActionId;

    public bool TryRecordResult(string guid, LevelKey level, MobAttackResultData result, long nowMs,
        out MobModifierEvent action)
    {
        if (this.history.TryGetValue(result.MobActionId, out var attack))
        {
            var started = attack.Started;
            var netIdMatchesMobNetIdAndResult = started.NetId == result.MobNetId && level == new LevelKey(started.LevelId, started.SubLevelIndex)
                && nowMs - started.ServerTimeMs <= RESULT_WINDOW_MS && result.HitIndex is > 0 and <= 256
                && result.HitIndex > attack.PlayerHits.GetValueOrDefault(guid) && Enum.IsDefined(result.Result)
                && (!result.SkillInterrupted || result.Result == MobAttackResultKind.Parried);
            if (netIdMatchesMobNetIdAndResult)
            {
                attack.PlayerHits[guid] = result.HitIndex;
                action = started;
                return true;
            }
        }
        action = null!;
        return false;
    }

    public void End(uint netId, string skillId, long nowMs)
    {
        if (!this.active.TryGetValue(netId, out var id) || !this.history.TryGetValue(id, out var attack))
        {
            return;
        }

        var skillIdDiffersFromExpectedSkillId = attack.Started.SkillId != skillId;
        if (skillIdDiffersFromExpectedSkillId)
        {
            return;
        }

        var action = attack.Started;
        this.Remove(netId);
        events.Enqueue(new MobModifierEvent
        {
            Epoch = action.Epoch,
            EntityKind = action.EntityKind,
            NetId = action.NetId,
            LevelId = action.LevelId,
            SubLevelIndex = action.SubLevelIndex,
            ActionId = action.ActionId,
            SkillId = action.SkillId,
            Kind = MobModifierEventKind.ActionEnded,
            ServerTimeMs = nowMs,
        });
    }
}
