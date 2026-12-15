namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels;

using dc.en.inter;
using dc.en;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Gameplay.Loot;
using NativeGoldNugget = dc.en.inter.GoldNugget;

/// <summary>Sends gold nugget interactions to the server.</summary>
internal sealed class GoldNuggets : IDisposable
{
    private const long RetryMs = 750;
    private readonly GuestGameSession session;
    private readonly HookGroup hooks = new();
    private readonly HashSet<GoldNuggetPosition> removedGoldNuggets = [];
    private readonly Dictionary<GoldNuggetPosition, long> nextGoldRequest = [];

    internal GoldNuggets(GuestGameSession session)
    {
        this.session = session;
        this.hooks.Subscribe(
            () => Hook_GoldNugget.onDie += this.Hook_GoldNugget_onDie,
            () => Hook_GoldNugget.onDie -= this.Hook_GoldNugget_onDie
        );
        this.hooks.Subscribe(
            () => Hook_GoldNugget.onActivate += this.Hook_GoldNugget_onActivate,
            () => Hook_GoldNugget.onActivate -= this.Hook_GoldNugget_onActivate
        );
    }

    private void Hook_GoldNugget_onDie(Hook_GoldNugget.orig_onDie orig, NativeGoldNugget self)
    {
        self.life = Math.Max(self.life, 1);
        this.RequestGoldNugget(self);
    }

    private void Hook_GoldNugget_onActivate(Hook_GoldNugget.orig_onActivate orig, NativeGoldNugget self, Hero by, bool lp)
    {
        if (ReferenceEquals(by, dc.pr.Game.Class.ME?.hero))
        {
            this.RequestGoldNugget(self);
        }
    }

    private int epoch = -1;

    internal void ReadFrame(WorldFrame frame)
    {
        var epochChanged = this.epoch != frame.Epoch;
        if (epochChanged)
        {
            this.Reset();
            this.epoch = frame.Epoch;
        }

        foreach (var source in frame.BrokenGoldNuggets ?? [])
        {
            if (this.removedGoldNuggets.Contains(source))
            {
                continue;
            }
            var level = GameLevels.ResolveLevel(dc.pr.Game.Class.ME, source.LevelId, source.SubLevelIndex);
            var nugget = level == null ? null : LootRules.FindGoldNugget(level, source.Cx, source.Cy);
            if (nugget != null)
            {
                nugget.destroy();
                this.removedGoldNuggets.Add(source);
                this.nextGoldRequest.Remove(source);
            }
        }
    }

    private void RequestGoldNugget(NativeGoldNugget nugget)
    {
        var hero = dc.pr.Game.Class.ME?.hero;
        if (hero == null || !LootRules.IsInPickupRange(nugget, hero))
        {
            return;
        }
        var level = GameLevels.KeyOf(nugget._level);
        var source = new GoldNuggetPosition(level.LevelId, level.SubLevelIndex, nugget.cx, nugget.cy);
        var now = this.session.SyncedTimeMs;
        var queuedGoldNuggetRequest = !this.removedGoldNuggets.Contains(source) && this.nextGoldRequest.GetValueOrDefault(source) <= now
            && this.session.Actions.RecordCommand(hero, new GoldNuggetRequestData { Cx = source.Cx, Cy = source.Cy });
        if (queuedGoldNuggetRequest)
        {
            this.nextGoldRequest[source] = now + RetryMs;
        }
    }

    internal void Reset()
    {
        this.removedGoldNuggets.Clear();
        this.nextGoldRequest.Clear();
    }

    public void Dispose() => this.hooks.Dispose();
}
