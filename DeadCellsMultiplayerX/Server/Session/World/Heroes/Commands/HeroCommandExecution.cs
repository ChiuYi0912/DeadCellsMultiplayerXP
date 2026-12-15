namespace DeadCellsMultiplayerX.Server.Session.World.Heroes.Commands;

using System.Diagnostics;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Server.Session.World.Mobs;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Networking.HeroMessages;
using DeadCellsMultiplayerX.Server.Session.World.Heroes.Combat;
using DeadCellsMultiplayerX.Server.Session.World.Heroes.Replication;
using DeadCellsMultiplayerX.Server.Session.World.Items;
using DeadCellsMultiplayerX.Server.Session.World.Loot;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Frames;
using MessagePack;
using Serilog;

internal sealed record HeroCommandContext(ServerHero Actor, HeroCommandMessage Command, Level Level, long ServerTimeMs,
        PosVector Position, ServerMobKillReports.Attack? Attack = null);

internal readonly record struct HeroCommandResult(HeroRejection Rejection, HeroEventMessage? Presentation = null);

internal sealed class HeroCommandExecution : IDisposable
{
    private static readonly ILogger Logger = Log.ForContext<HeroCommandExecution>();
    private readonly HeroEventOutbox events;
    private readonly ServerHeroRoster heroes;
    private readonly SpawnSynchronizer spawns;
    private readonly ClientFrameCollector frames;
    private readonly ServerMobKillReports mobKills;
    private readonly ServerMobs mobs;
    private readonly Func<long> clock;
    private readonly Game game;
    private readonly ServerLoot loot;
    private readonly ServerItemDrops itemDrops;
    private readonly HeroMessageReceiver<HeroCommandContext, HeroCommandResult> receiver;
    private bool disposed;

    public HeroCommandExecution(HeroEventOutbox events, ServerHeroRoster heroes, SpawnSynchronizer spawns,
        ServerHeroCombat combat, ServerWorld world, Func<long> clock)
    {
        this.events = events;
        this.heroes = heroes;
        this.spawns = spawns;
        this.frames = world.ClientFrames;
        this.clock = clock;
        this.loot = world.Loot;
        this.itemDrops = world.ItemDrops;
        this.game = Game.Class.ME;
        this.mobKills = new(world.Entities, world.Mobs);
        this.mobs = world.Mobs;
        var doors = world.Doors;
        this.receiver = new HeroMessageReceiver<HeroCommandContext, HeroCommandResult>(HeroMessageProtocol.Catalog,
            HeroMessageDirection.ClientToServer);
        this.receiver.Bind<WeaponExecuteData>(combat.ExecuteWeapon);
        this.receiver.Bind<BowReleaseData>(combat.ReleaseBow);
        this.receiver.Bind<SkillUseData>(combat.ExecuteSkill);
        this.receiver.Bind<ShieldControlData>(combat.ExecuteShield);
        this.receiver.Bind<HeroActionCancelledData>(this.RecordActionCancellation);
        this.receiver.Bind<MobAttackResultData>(this.ObserveMobAttack);
        this.receiver.Bind<MobKillReportData>(this.ReportMobKill);
        this.receiver.Bind<MobDamageReportData>(this.ReportMobDamage);
        this.receiver.Bind<ItemDropPickupData>(this.PickUpItemDrop);
        this.receiver.Bind<GoldNuggetRequestData>(this.BreakGoldNugget);
        this.receiver.Bind<DoorStateReportData>((context, data) => new HeroCommandResult(doors.ApplyReport(context.Actor, context.Level, data)));
        this.receiver.Seal();
    }

    public HeroCommandJournal Journal { get; } = new();

    public void SettleMobKills(int epoch, long nowMs)
    {
        var isCurrentActorEpoch = !this.disposed && this.events.Epoch == epoch;
        if (isCurrentActorEpoch)
        {
            this.mobKills.Tick(nowMs);
        }
    }

    internal void Execute(string senderGuid, HeroCommandMessage command)
    {
        if (!this.heroes.TryGet(senderGuid, out var actor))
        {
            return;
        }
        if (actor.Commands.TryGetCached(command.CommandId, out var cached) && cached != null)
        {
            foreach (var message in cached)
            {
                this.events.RecordEvent(message);
            }
            return;
        }
        if (!actor.Commands.TryBegin(command.CommandId))
        {
            return;
        }
        var started = Stopwatch.GetTimestamp();
        var now = this.clock();
        var attack = this.mobKills.TrackAction(actor, command, now);
        HeroCommandResult result;
        try
        {
            var rejection = this.Prepare(senderGuid, command, actor, now, out var context);
            result = rejection == HeroRejection.None
                ? this.receiver.Receive(command.TypeId, command.Payload, context! with { Attack = attack })
                : new HeroCommandResult(rejection);
        }
        catch (Exception exception) when (exception is InvalidDataException or MessagePackSerializationException)
        {
            Logger.Warning(exception, "Invalid hero message: guid={Guid} cmd={CommandId} type={TypeId}",
                senderGuid, command.CommandId, command.TypeId);
            result = new HeroCommandResult(HeroRejection.InvalidRequest);
        }
        catch (Exception exception)
        {
            // 原生入口可能已产生部分副作用；缓存拒绝结果，不因补发再次执行。
            Logger.Error(exception, "Hero execution failed: guid={Guid} cmd={CommandId} type={TypeId}",
                senderGuid, command.CommandId, command.TypeId);
            result = new HeroCommandResult(HeroRejection.ExecutionException);
        }
        var actorChanged = this.disposed || command.Epoch != this.events.Epoch || !this.heroes.TryGet(senderGuid, out var current) || !ReferenceEquals(actor, current);
        if (actorChanged)
        {
            return;
        }
        attack?.ReplayResult = result.Rejection;
        var typeIdMatchesMobDamageReport = command.TypeId == HeroMessageIds.MobDamageReport;
        if (typeIdMatchesMobDamageReport)
        {
            actor.LastMobDamageCommand = command.CommandId;
        }
        var receipt = this.events.CreateEvent(senderGuid, command.CommandId, now, command.LevelId,
            command.SubLevelIndex, command.HeroGeneration, new CommandResultData
            {
                Accepted = result.Rejection == HeroRejection.None,
                Rejection = result.Rejection,
            });
        var presentation = result.Presentation;
        HeroEventMessage[] events = presentation != null ? [receipt, presentation] : [receipt];
        actor.Commands.Record(command.CommandId, [receipt]);
        foreach (var message in events)
        {
            this.events.RecordEvent(message);
        }
        this.Journal.Record(new HeroCommandJournal.Entry(now, senderGuid, command.Epoch, command.CommandId,
            $"0x{command.TypeId:X}", -1, result.Rejection.ToString(), Stopwatch.GetElapsedTime(started).TotalMilliseconds));
    }

    private HeroRejection Prepare(string guid, HeroCommandMessage command, ServerHero actor, long now, out HeroCommandContext? context)
    {
        context = null;
        var payloadIsMissingOrPayloadIsEmpty = command.Payload == null || command.Payload.Length == 0;
        if (payloadIsMissingOrPayloadIsEmpty)
        {
            return HeroRejection.InvalidRequest;
        }
        var game = this.game;
        var gameIsMissing = game == null;
        if (gameIsMissing)
        {
            return HeroRejection.GameUnavailable;
        }
        if (!this.frames.TryGetHeroState(guid, out var state) || state == null)
        {
            return HeroRejection.NoClientState;
        }
        var stateAndTypeIdMatchesRange = (state.IsDead || state.Life <= 0)
            && command.TypeId is not (HeroMessageIds.MobAttackResult or HeroMessageIds.HeroActionCancelled
                or HeroMessageIds.MobKillReport or HeroMessageIds.MobDamageReport);
        if (stateAndTypeIdMatchesRange)
        {
            return HeroRejection.HeroDead;
        }
        var isCommandFromOldHeroState = command.LevelId != state.LevelId || command.SubLevelIndex != state.SubLevelIndex
            || command.HeroGeneration != state.HeroGeneration;
        if (isCommandFromOldHeroState)
        {
            return HeroRejection.LevelMismatch;
        }
        var level = GameLevels.ResolveLevel(game, state.LevelId, state.SubLevelIndex);
        if (level == null)
        {
            return HeroRejection.LevelUnavailable;
        }
        if (state.Pos == null)
        {
            return HeroRejection.GhostUnavailable;
        }
        if (!this.heroes.SyncHeroScope(actor, level, state.Pos, state.HeroGeneration))
        {
            return HeroRejection.LevelMismatch;
        }
        this.spawns.Sync(actor);
        context = new HeroCommandContext(actor, command, level, now, state.Pos);
        return HeroRejection.None;
    }

    private HeroCommandResult PickUpItemDrop(HeroCommandContext context, ItemDropPickupData data)
    {
        SyncPickupPosition(context);
        return new HeroCommandResult(this.itemDrops.PickUp(context.Actor, context.Level, data));
    }

    private HeroCommandResult BreakGoldNugget(HeroCommandContext context, GoldNuggetRequestData data)
    {
        SyncPickupPosition(context);
        return new HeroCommandResult(this.loot.BreakGoldNugget(context.Actor, context.Level, data));
    }

    private HeroCommandResult RecordActionCancellation(HeroCommandContext context, HeroActionCancelledData _)
    {
        var id = context.Command.ActionId;
        if (!context.Actor.TryFinishAction(id))
        {
            return new HeroCommandResult(HeroRejection.InvalidRequest);
        }
        return new HeroCommandResult(HeroRejection.None);
    }

    private HeroCommandResult ObserveMobAttack(HeroCommandContext context, MobAttackResultData data)
        => this.mobs.RecordAttackResult(context.Actor, data)
            ? this.Executed(context, new MobAttackObservedData
            {
                MobNetId = data.MobNetId,
                MobActionId = data.MobActionId,
                HitIndex = data.HitIndex,
                Result = data.Result,
            })
            : new HeroCommandResult(HeroRejection.InvalidRequest);

    private HeroCommandResult ReportMobKill(HeroCommandContext context, MobKillReportData data)
        => new(this.mobKills.Receive(context.Actor, context.Level, context.Command, data, context.ServerTimeMs)
            ? HeroRejection.None : HeroRejection.InvalidRequest);

    private HeroCommandResult ReportMobDamage(HeroCommandContext context, MobDamageReportData data)
        => new(this.mobKills.ReceiveDamage(context.Actor, context.Level, context.Command, data, context.ServerTimeMs)
            ? HeroRejection.None : HeroRejection.InvalidRequest);

    private static void SyncPickupPosition(HeroCommandContext context)
    {
        var pos = context.Position;
        context.Actor.SetTransform(pos.CX, pos.CY, pos.XR, pos.XY, pos.DIR, pos.DX, pos.DY);
    }

    private HeroCommandResult Executed<TData>(HeroCommandContext context, TData data) where TData : class
        => new(HeroRejection.None, this.events.CreateEvent(context.Actor.OwnerGuid, context.Command.CommandId,
            context.ServerTimeMs, context.Command.LevelId, context.Command.SubLevelIndex, context.Command.HeroGeneration, data));

    public void Dispose()
    {
        this.disposed = true;
        this.receiver.Dispose();
        this.mobKills.Clear();
        this.Journal.Clear();
    }
}
