namespace DeadCellsMultiplayerX.Server.World.Heroes.Actions.Commands;

using System.Diagnostics;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Loadout;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Utilities;
using DeadCellsMultiplayerX.Networking.HeroMessages;
using DeadCellsMultiplayerX.Server.World.Heroes.Actions.Execution;
using DeadCellsMultiplayerX.Server.World.Heroes.Replication;
using DeadCellsMultiplayerX.Server.World.Loot;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using DeadCellsMultiplayerX.Server.World.Replication.Frames;
using MessagePack;
using Serilog;

internal sealed class ServerHeroMessages : IDisposable
{
    private static readonly ILogger Logger = Log.ForContext<ServerHeroMessages>();
    private readonly ServerActorState actors;
    private readonly ServerHeroManager heroes;
    private readonly SpawnSynchronizer spawns;
    private readonly ClientFrameCollector frames;
    private readonly MobRewind rewind;
    private readonly Func<long> clock;
    private readonly Game game;
    private readonly ServerLootRuntime loot;
    private readonly HeroMessageReceiver<Context, ExecutionResult> receiver;
    private bool disposed;

    public ServerHeroMessages(ServerActorState actors, ServerHeroManager heroes, SpawnSynchronizer spawns,
        ClientFrameCollector frames, ServerEntityRegistry entities, ServerEntityHistory history,
        Func<long> clock, ServerLootRuntime loot)
    {
        this.actors = actors;
        this.heroes = heroes;
        this.spawns = spawns;
        this.frames = frames;
        this.clock = clock;
        this.loot = loot;
        this.game = Game.Class.ME;
        this.rewind = new MobRewind(entities, history);
        this.receiver = new HeroMessageReceiver<Context, ExecutionResult>(HeroMessageProtocol.Codec,
            HeroMessageDirection.ClientToServer);
        this.receiver.Bind<WeaponExecuteData>(this.ExecuteWeapon);
        this.receiver.Bind<BowReleaseData>(this.ReleaseBow);
        this.receiver.Bind<SkillUseData>(this.ExecuteSkill);
        this.receiver.Bind<ShieldControlData>(this.ExecuteShield);
        this.receiver.Bind<LootPickupData>(this.PickUpLoot);
        this.receiver.Bind<MobLootRequestData>(this.RequestMobLoot);
        this.receiver.Bind<GoldNuggetRequestData>(this.BreakGoldNugget);
        this.receiver.Seal();
    }

    public HeroCommandJournal Journal { get; } = new();

    public void BeginEpoch() => this.Journal.Clear();

    public void Handle(string senderGuid, HeroCommandMessage? command)
    {
        if (this.disposed || command == null || string.IsNullOrWhiteSpace(senderGuid)
            || command.CommandId <= 0 || this.actors.Epoch < 0 || command.Epoch != this.actors.Epoch)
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
        var started = Stopwatch.GetTimestamp();
        var now = this.clock();
        ExecutionResult result;
        try
        {
            var rejection = this.Prepare(senderGuid, command, actor, now, out var context);
            result = rejection == HeroRejection.None
                ? this.receiver.Receive(command.TypeId, command.Payload, context!)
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
        if (this.disposed || command.Epoch != this.actors.Epoch || (!this.heroes.TryGet(senderGuid, out var current) || !ReferenceEquals(actor, current)))
        {
            return;
        }
        var receipt = this.actors.CreateEvent(senderGuid, command.CommandId, now, command.LevelId,
            command.SubLevelIndex, new CommandResultData
            {
                Accepted = result.Rejection == HeroRejection.None,
                Rejection = result.Rejection,
            });
        HeroEventMessage[] events = result.Presentation is { } presentation ? [receipt, presentation] : [receipt];
        actor.Commands.Record(command.CommandId, events);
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
        if (command.Payload == null || command.Payload.Length == 0)
        {
            return HeroRejection.InvalidRequest;
        }
        var game = this.game;
        if (game == null)
        {
            return HeroRejection.GameUnavailable;
        }
        if (!this.frames.TryGetHeroState(guid, out var state) || state == null)
        {
            return HeroRejection.NoClientState;
        }
        if (state.IsDead || state.Life <= 0)
        {
            return HeroRejection.HeroDead;
        }
        if (command.LevelId != state.LevelId || command.SubLevelIndex != state.SubLevelIndex)
        {
            return HeroRejection.LevelMismatch;
        }
        var level = LevelUtils.ResolveLevel(game, state.LevelId, state.SubLevelIndex);
        if (level == null)
        {
            return HeroRejection.LevelUnavailable;
        }
        if (state.Pos == null)
        {
            return HeroRejection.GhostUnavailable;
        }
        this.heroes.ChangeLevel(actor, level, state.Pos);
        this.spawns.Sync(actor);
        context = new Context(actor, command, level, now, state.Pos);
        return HeroRejection.None;
    }

    private ExecutionResult PickUpLoot(Context context, LootPickupData data)
    {
        SyncLootPosition(context);
        return new ExecutionResult(this.loot.PickUp(context.Actor, context.Level, data.NetId));
    }

    private ExecutionResult BreakGoldNugget(Context context, GoldNuggetRequestData data)
    {
        SyncLootPosition(context);
        return new ExecutionResult(this.loot.BreakGoldNugget(context.Actor, context.Level, data));
    }

    private static void SyncLootPosition(Context context)
    {
        var pos = context.Position;
        context.Actor.SetTransform(pos.CX, pos.CY, pos.XR, pos.XY, pos.DIR, pos.DX, pos.DY);
    }

    private ExecutionResult RequestMobLoot(Context context, MobLootRequestData data)
        => new(this.loot.HasNativeMobDrop(context.Level, data.SourceNetId)
            ? HeroRejection.None : HeroRejection.NotReady);

    private ExecutionResult ExecuteWeapon(Context context, WeaponExecuteData data)
    {
        var rejection = ResolveItem(context, EquipmentCategory.Weapon, data.Slot, data.ItemPermanentId, out var item);
        if (rejection != HeroRejection.None)
        {
            return new ExecutionResult(rejection);
        }
        using (this.rewind.Begin(context.Level, context.Command.ClientTimeMs, context.ServerTimeMs))
        {
            rejection = context.Actor.Weapons.Execute(data);
        }
        if (rejection != HeroRejection.None)
        {
            return new ExecutionResult(rejection);
        }
        return this.Executed(context, new WeaponExecutedData
        {
            Slot = data.Slot,
            Item = item!,
            Cycle = data.Cycle,
            State = HeroSyncNative.CaptureExecutionState(context.Actor.Hero),
        });
    }

    private ExecutionResult ExecuteSkill(Context context, SkillUseData data)
    {
        var rejection = ResolveItem(context, EquipmentCategory.Active, data.Slot, data.ItemPermanentId, out var item);
        if (rejection != HeroRejection.None)
        {
            return new ExecutionResult(rejection);
        }
        rejection = context.Actor.Skills.Execute(data);
        if (rejection != HeroRejection.None)
        {
            return new ExecutionResult(rejection);
        }
        return this.Executed(context, new SkillUsedData
        {
            Slot = data.Slot,
            Item = item!,
            State = HeroSyncNative.CaptureExecutionState(context.Actor.Hero),
        });
    }

    private ExecutionResult ReleaseBow(Context context, BowReleaseData data)
    {
        var rejection = ResolveItem(context, EquipmentCategory.Weapon, data.Slot, data.ItemPermanentId, out var item);
        if (rejection != HeroRejection.None)
        {
            return new ExecutionResult(rejection);
        }
        // 保留武器执行点的目标回退；发射结束即恢复，不跨弹丸飞行持有作用域。
        using (this.rewind.Begin(context.Level, context.Command.ClientTimeMs, context.ServerTimeMs))
        {
            rejection = context.Actor.Weapons.Execute(data);
        }
        if (rejection != HeroRejection.None)
        {
            return new ExecutionResult(rejection);
        }
        return this.Executed(context, new BowReleasedData
        {
            Slot = data.Slot,
            Item = item!,
            Cycle = data.Cycle,
            ChargeFrames = data.ChargeFrames,
            State = HeroSyncNative.CaptureExecutionState(context.Actor.Hero),
        });
    }

    private ExecutionResult ExecuteShield(Context context, ShieldControlData data)
    {
        var rejection = ResolveItem(context, EquipmentCategory.Weapon, data.Slot, data.ItemPermanentId, out _);
        if (rejection != HeroRejection.None)
        {
            return new ExecutionResult(rejection);
        }
        rejection = context.Actor.Weapons.Execute(data, context.ServerTimeMs,
            Math.Max(0, context.ServerTimeMs - context.Command.ClientTimeMs));
        if (rejection != HeroRejection.None)
        {
            return new ExecutionResult(rejection);
        }
        return this.Executed(context, new ShieldControlledData { Slot = data.Slot, Phase = data.Phase });
    }

    private static HeroRejection ResolveItem(Context context, EquipmentCategory category, int slot,
        int permanentId, out ItemRef? item)
    {
        item = null;
        if (slot is < 0 or > 1)
        {
            return HeroRejection.InvalidSlot;
        }
        return !context.Actor.Loadout.TryResolve(category, slot, out item) || item?.PermanentId != permanentId
            ? HeroRejection.LoadoutUnavailable : HeroRejection.None;
    }

    private ExecutionResult Executed<TData>(Context context, TData data) where TData : class
        => new(HeroRejection.None, this.actors.CreateEvent(context.Actor.OwnerGuid, context.Command.CommandId,
            context.ServerTimeMs, context.Command.LevelId, context.Command.SubLevelIndex, data));

    public void Dispose()
    {
        this.disposed = true;
        this.receiver.Dispose();
        this.Journal.Clear();
    }

    private sealed record Context(ServerHero Actor, HeroCommandMessage Command, Level Level, long ServerTimeMs, PosVector Position);
    private readonly record struct ExecutionResult(HeroRejection Rejection, HeroEventMessage? Presentation = null);
}
