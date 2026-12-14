namespace DeadCellsMultiplayerX.Server.World.Heroes.Actions;

using System.Diagnostics;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Loadout;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Gameplay.Heroes;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Networking.HeroMessages;
using DeadCellsMultiplayerX.Server.World.Doors;
using DeadCellsMultiplayerX.Server.World.Heroes.Combat;
using DeadCellsMultiplayerX.Server.World.Heroes.Replication;
using DeadCellsMultiplayerX.Server.World.Items;
using DeadCellsMultiplayerX.Server.World.Loot;
using DeadCellsMultiplayerX.Server.World.Replication.Frames;
using MessagePack;
using Serilog;

internal sealed class ServerHeroMessages : IDisposable
{
    private static readonly ILogger Logger = Log.ForContext<ServerHeroMessages>();
    private readonly ServerActorState actors;
    private readonly ServerHeroRoster heroes;
    private readonly SpawnSynchronizer spawns;
    private readonly ClientFrameCollector frames;
    private readonly ServerHeroCombat combat;
    private readonly ServerMobKillReports mobKills;
    private readonly Func<ServerHero, MobAttackResultData, bool> reportMobAttack;
    private readonly Func<long> clock;
    private readonly Game game;
    private readonly ServerLootRuntime loot;
    private readonly ServerItemDropHandler itemDrops;
    private readonly HeroMessageReceiver<Context, ExecutionResult> receiver;
    private bool disposed;

    public ServerHeroMessages(ServerActorState actors, ServerHeroRoster heroes, SpawnSynchronizer spawns,
        ClientFrameCollector frames, ServerHeroCombat combat, ServerMobKillReports mobKills, Func<ServerHero, MobAttackResultData, bool> reportMobAttack,
        Func<long> clock, ServerLootRuntime loot, ServerItemDropHandler itemDrops, ServerDoorEntityHandler doors)
    {
        this.actors = actors;
        this.heroes = heroes;
        this.spawns = spawns;
        this.frames = frames;
        this.clock = clock;
        this.loot = loot;
        this.itemDrops = itemDrops;
        this.game = Game.Class.ME;
        this.combat = combat;
        this.mobKills = mobKills;
        this.reportMobAttack = reportMobAttack;
        this.receiver = new HeroMessageReceiver<Context, ExecutionResult>(HeroMessageProtocol.Catalog,
            HeroMessageDirection.ClientToServer);
        this.receiver.Bind<WeaponExecuteData>(this.ExecuteWeapon);
        this.receiver.Bind<BowReleaseData>(this.ReleaseBow);
        this.receiver.Bind<SkillUseData>(this.ExecuteSkill);
        this.receiver.Bind<ShieldControlData>(this.ExecuteShield);
        this.receiver.Bind<HeroActionCancelledData>(this.RecordActionCancellation);
        this.receiver.Bind<MobAttackResultData>(this.ObserveMobAttack);
        this.receiver.Bind<MobKillReportData>(this.ReportMobKill);
        this.receiver.Bind<MobDamageReportData>(this.ReportMobDamage);
        this.receiver.Bind<ItemDropPickupData>(this.PickUpItemDrop);
        this.receiver.Bind<GoldNuggetRequestData>(this.BreakGoldNugget);
        this.receiver.Bind<DoorStateReportData>((context, data) => new ExecutionResult(doors.ApplyReport(context.Actor, context.Level, data)));
        this.receiver.Seal();
    }

    public HeroCommandJournal Journal { get; } = new();

    public void BeginEpoch()
    {
        this.Journal.Clear();
        this.mobKills.Clear();
    }

    public void SettleMobKills(int epoch, long nowMs)
    {
        var isCurrentActorEpoch = !this.disposed && this.actors.Epoch == epoch;
        if (isCurrentActorEpoch)
        {
            this.mobKills.Tick(nowMs);
        }
    }

    public void Handle(string senderGuid, HeroCommandMessage? command)
    {
        if (this.disposed || command == null)
        {
            return;
        }

        var hasInvalidCommandSenderOrEpoch = string.IsNullOrWhiteSpace(senderGuid)
            || command.CommandId <= 0 || this.actors.Epoch < 0 || command.Epoch != this.actors.Epoch;
        if (hasInvalidCommandSenderOrEpoch)
        {
            return;
        }
        if (!this.heroes.TryGet(senderGuid, out var actor))
        {
            return;
        }
        if (actor.Commands.TryGetCached(command.CommandId, out var cached) && cached != null)
        {
            foreach (var message in cached)
            {
                this.actors.RecordEvent(message);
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
        ExecutionResult result;
        try
        {
            var rejection = this.Prepare(senderGuid, command, actor, now, out var context);
            result = rejection == HeroRejection.None
                ? this.receiver.Receive(command.TypeId, command.Payload, context! with { Attack = attack })
                : new ExecutionResult(rejection);
        }
        catch (Exception exception) when (exception is InvalidDataException or MessagePackSerializationException)
        {
            Logger.Warning(exception, "Invalid hero message: guid={Guid} cmd={CommandId} type={TypeId}",
                senderGuid, command.CommandId, command.TypeId);
            result = new ExecutionResult(HeroRejection.InvalidRequest);
        }
        catch (Exception exception)
        {
            // 原生入口可能已产生部分副作用；缓存拒绝结果，不因补发再次执行。
            Logger.Error(exception, "Hero execution failed: guid={Guid} cmd={CommandId} type={TypeId}",
                senderGuid, command.CommandId, command.TypeId);
            result = new ExecutionResult(HeroRejection.ExecutionException);
        }
        var cannotHandleNow = this.disposed || command.Epoch != this.actors.Epoch || !this.heroes.TryGet(senderGuid, out var current) || !ReferenceEquals(actor, current);
        if (cannotHandleNow)
        {
            return;
        }
        if (attack != null)
        {
            attack.ReplayResult = result.Rejection;
        }
        var typeIdMatchesMobDamageReport = command.TypeId == HeroMessageIds.MobDamageReport;
        if (typeIdMatchesMobDamageReport)
        {
            actor.LastMobDamageCommand = command.CommandId;
        }
        var receipt = this.actors.CreateEvent(senderGuid, command.CommandId, now, command.LevelId,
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
            this.actors.RecordEvent(message);
        }
        this.Journal.Record(new HeroCommandJournal.Entry(now, senderGuid, command.Epoch, command.CommandId,
            $"0x{command.TypeId:X}", -1, result.Rejection.ToString(), Stopwatch.GetElapsedTime(started).TotalMilliseconds));
    }

    private HeroRejection Prepare(string guid, HeroCommandMessage command, ServerHero actor, long now, out Context? context)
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
        context = new Context(actor, command, level, now, state.Pos);
        return HeroRejection.None;
    }

    private ExecutionResult PickUpItemDrop(Context context, ItemDropPickupData data)
    {
        SyncPickupPosition(context);
        return new ExecutionResult(this.itemDrops.PickUp(context.Actor, context.Level, data));
    }

    private ExecutionResult BreakGoldNugget(Context context, GoldNuggetRequestData data)
    {
        SyncPickupPosition(context);
        return new ExecutionResult(this.loot.BreakGoldNugget(context.Actor, context.Level, data));
    }

    private ExecutionResult RecordActionCancellation(Context context, HeroActionCancelledData _)
    {
        var id = context.Command.ActionId;
        if (!context.Actor.TryFinishAction(id))
        {
            return new ExecutionResult(HeroRejection.InvalidRequest);
        }
        return new ExecutionResult(HeroRejection.None);
    }

    private ExecutionResult ObserveMobAttack(Context context, MobAttackResultData data)
        => this.reportMobAttack(context.Actor, data)
            ? this.Executed(context, new MobAttackObservedData
            {
                MobNetId = data.MobNetId,
                MobActionId = data.MobActionId,
                HitIndex = data.HitIndex,
                Result = data.Result,
            })
            : new ExecutionResult(HeroRejection.InvalidRequest);

    private ExecutionResult ReportMobKill(Context context, MobKillReportData data)
        => new(this.mobKills.Receive(context.Actor, context.Level, context.Command, data, context.ServerTimeMs)
            ? HeroRejection.None : HeroRejection.InvalidRequest);

    private ExecutionResult ReportMobDamage(Context context, MobDamageReportData data)
        => new(this.mobKills.ReceiveDamage(context.Actor, context.Level, context.Command, data, context.ServerTimeMs)
            ? HeroRejection.None : HeroRejection.InvalidRequest);

    private static void SyncPickupPosition(Context context)
    {
        var pos = context.Position;
        context.Actor.SetTransform(pos.CX, pos.CY, pos.XR, pos.XY, pos.DIR, pos.DX, pos.DY);
    }

    private static bool BeginReleasedAction(Context context)
    {
        var pose = context.Command.ReleasePose;
        var map = context.Level.map;
        if (pose == null)
        {
            return false;
        }

        var mapIsMissingOrNotTryFinishAction = map == null || context.Command.ActionId <= 0
            || (uint)pose.CX >= (uint)map.wid || (uint)pose.CY >= (uint)map.hei
            || pose.Dir is not (-1 or 1) || !double.IsFinite(pose.XR) || !double.IsFinite(pose.YR)
            || Math.Abs(pose.XR) > 2 || Math.Abs(pose.YR) > 2
            || !double.IsFinite(pose.DX) || !double.IsFinite(pose.DY)
            || !context.Actor.TryFinishAction(context.Command.ActionId);
        if (mapIsMissingOrNotTryFinishAction)
        {
            return false;
        }

        context.Actor.SetTransform(pose.CX, pose.CY, pose.XR, pose.YR, pose.Dir, pose.DX, pose.DY);
        return true;
    }

    private ExecutionResult ExecuteWeapon(Context context, WeaponExecuteData data)
    {
        var rejection = ResolveItem(context, EquipmentCategory.Weapon, data.Slot, data.ItemPermanentId, out var item);
        var wasRejected = rejection != HeroRejection.None;
        if (wasRejected)
        {
            return new ExecutionResult(rejection);
        }
        if (!BeginReleasedAction(context))
        {
            return new ExecutionResult(HeroRejection.InvalidRequest);
        }
        using var heroContext = HeroContextScope.Enter(context.Level.game, context.Actor.Hero);
        return new ExecutionResult(this.combat.ReleaseWeapon(context.Actor, data, context.ServerTimeMs, context.Attack,
            () => this.PublishWeaponRelease(context, new WeaponExecutedData
            {
                Slot = data.Slot,
                Item = item!,
                Cycle = data.Cycle,
                State = HeroActions.CaptureExecutionState(context.Actor.Hero),
            })));
    }

    private ExecutionResult ExecuteSkill(Context context, SkillUseData data)
    {
        var rejection = ResolveItem(context, EquipmentCategory.Active, data.Slot, data.ItemPermanentId, out _);
        var wasCommitRejected = rejection != HeroRejection.None;
        if (wasCommitRejected)
        {
            return new ExecutionResult(rejection);
        }
        if (!BeginReleasedAction(context))
        {
            return new ExecutionResult(HeroRejection.InvalidRequest);
        }
        using var heroContext = HeroContextScope.Enter(context.Level.game, context.Actor.Hero);
        return new ExecutionResult(this.combat.ReleaseSkill(context.Actor, data, context.Attack));
    }

    private ExecutionResult ReleaseBow(Context context, BowReleaseData data)
    {
        var rejection = ResolveItem(context, EquipmentCategory.Weapon, data.Slot, data.ItemPermanentId, out var item);
        var wasExecutionRejected = rejection != HeroRejection.None;
        if (wasExecutionRejected)
        {
            return new ExecutionResult(rejection);
        }
        if (!BeginReleasedAction(context))
        {
            return new ExecutionResult(HeroRejection.InvalidRequest);
        }
        using var heroContext = HeroContextScope.Enter(context.Level.game, context.Actor.Hero);
        return new ExecutionResult(this.combat.ReleaseBow(context.Actor, data, context.ServerTimeMs, context.Attack,
            () => this.PublishWeaponRelease(context, new BowReleasedData
            {
                Slot = data.Slot,
                Item = item!,
                Cycle = data.Cycle,
                ChargeFrames = data.ChargeFrames,
                State = HeroActions.CaptureExecutionState(context.Actor.Hero),
            })));
    }

    private ExecutionResult ExecuteShield(Context context, ShieldControlData data)
    {
        var rejection = ResolveItem(context, EquipmentCategory.Weapon, data.Slot, data.ItemPermanentId, out _);
        var wasPickupRejected = rejection != HeroRejection.None;
        if (wasPickupRejected)
        {
            return new ExecutionResult(rejection);
        }
        var cannotExecuteShield = !Enum.IsDefined(data.Phase)
            || HeroActions.ResolveWeapon(context.Actor.Hero, data.Slot, data.ItemPermanentId, out var weapon) != HeroRejection.None
            || weapon is not dc.tool.weap.BaseShield;
        if (cannotExecuteShield)
        {
            return new ExecutionResult(HeroRejection.InvalidRequest);
        }
        return this.Executed(context, new ShieldControlledData { Slot = data.Slot, Phase = data.Phase });
    }

    private static HeroRejection ResolveItem(Context context, EquipmentCategory category, int slot,
        int permanentId, out ItemRef? item)
    {
        item = null;
        var slotOutsideRange = slot is < 0 or > 1;
        if (slotOutsideRange)
        {
            return HeroRejection.InvalidSlot;
        }
        return !context.Actor.Loadout.TryResolve(category, slot, out item) || item?.PermanentId != permanentId
            ? HeroRejection.LoadoutUnavailable : HeroRejection.None;
    }

    private ExecutionResult Executed<TData>(Context context, TData data) where TData : class
        => new(HeroRejection.None, this.actors.CreateEvent(context.Actor.OwnerGuid, context.Command.CommandId,
            context.ServerTimeMs, context.Command.LevelId, context.Command.SubLevelIndex, context.Command.HeroGeneration, data));

    private void PublishWeaponRelease<TData>(Context context, TData data) where TData : class
    {
        var matchesCurrentWorld = !this.disposed && this.actors.Epoch == context.Command.Epoch && context.Actor.MatchesLevel(context.Level)
            && context.Actor.HeroGeneration == context.Command.HeroGeneration;
        if (matchesCurrentWorld)
        {
            this.actors.RecordEvent(this.actors.CreateEvent(context.Actor.OwnerGuid, context.Command.CommandId,
                this.clock(), context.Command.LevelId, context.Command.SubLevelIndex, context.Command.HeroGeneration, data));
        }
    }

    public void Dispose()
    {
        this.disposed = true;
        this.receiver.Dispose();
        this.mobKills.Clear();
        this.Journal.Clear();
    }

    private sealed record Context(ServerHero Actor, HeroCommandMessage Command, Level Level, long ServerTimeMs,
        PosVector Position, ServerMobKillReports.Attack? Attack = null);
    private readonly record struct ExecutionResult(HeroRejection Rejection, HeroEventMessage? Presentation = null);
}
