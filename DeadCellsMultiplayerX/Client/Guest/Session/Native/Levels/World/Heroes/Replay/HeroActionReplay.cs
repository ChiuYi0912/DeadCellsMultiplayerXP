namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Heroes.Replay;

using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Heroes.Remote;
using DeadCellsMultiplayerX.Client.Guest.Session.Recording;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Networking.HeroMessages;
using DeadCellsMultiplayerX.Networking.Time;
using Serilog;

/// <summary>World-owned receiver: receipts are immediate; presentation follows the snapshot timeline.</summary>
internal sealed class HeroActionReplay : IDisposable
{
    private readonly string localGuid;
    private readonly RemoteHeroes heroes;
    private const long MAX_EVENT_AGE_MS = 2000;
    private static readonly ILogger Logger = Log.ForContext<HeroActionReplay>();
    private readonly HeroEventTimeline timeline = new();
    private readonly HashSet<(string Caster, long EventId)> appliedActions = [];
    private readonly HeroMessageReceiver<HeroEventMessage, bool> receiver;
    private int lastEpoch = int.MinValue;
    private bool disposed;

    internal HeroActionReplay(string localGuid, LocalHeroRecorder actions, RemoteHeroes heroes)
    {
        this.localGuid = localGuid;
        this.heroes = heroes;
        this.receiver = new(HeroMessageProtocol.Catalog,
            HeroMessageDirection.ServerToClient);
        this.receiver.Bind<CommandResultData>(actions.AcknowledgeCommand);
        this.receiver.Bind<WeaponExecutedData>(heroes.Present);
        this.receiver.Bind<BowReleasedData>(heroes.Present);
        this.receiver.Bind<ShieldControlledData>(heroes.Present);
        this.receiver.Bind<MobAttackObservedData>(heroes.Present);
        this.receiver.Bind<HeroVisualEffectData>(heroes.Present);
        this.receiver.Seal();
        heroes.HeroRemoved += this.timeline.RemoveHero;
    }

    private void BeginFrame(WorldFrame frame)
    {
        var disposedOrFrameEpochAtMostLastEpoch = this.disposed || frame.Epoch <= this.lastEpoch;
        if (disposedOrFrameEpochAtMostLastEpoch)
        {
            return;
        }
        this.Clear();
        this.lastEpoch = frame.Epoch;
    }

    internal void ReadReceipts(WorldFrame frame)
        => this.ReadFrame(frame, HeroMessageDelivery.Immediate);

    internal void QueuePresentation(WorldFrame frame)
        => this.ReadFrame(frame, HeroMessageDelivery.PresentationTimeline);

    private void ReadFrame(WorldFrame frame, HeroMessageDelivery delivery)
    {
        this.BeginFrame(frame);
        if (this.disposed || frame.Epoch != this.lastEpoch || frame.HeroEvents == null)
        {
            return;
        }
        var isActionHistoryOverCapacity = this.appliedActions.Count > 8192;
        if (isActionHistoryOverCapacity)
        {
            this.appliedActions.Clear();
        }
        foreach (var message in frame.HeroEvents)
        {
            if (this.disposed)
            {
                return;
            }
            if (message == null)
            {
                continue;
            }

            var isInvalidHeroEvent = message.Epoch != frame.Epoch || message.EventId <= 0;
            if (isInvalidHeroEvent)
            {
                continue;
            }
            if (!HeroMessageProtocol.Catalog.TryGet(message.TypeId, out var definition))
            {
                Logger.Warning("Unknown hero message type: caster={Caster} event={EventId} type={TypeId}",
                    message.CasterGuid, message.EventId, message.TypeId);
                continue;
            }
            var deliveryDiffersFromExpectedDelivery = definition.Delivery != delivery;
            if (deliveryDiffersFromExpectedDelivery)
            {
                continue;
            }
            var deliveryMatchesImmediate = delivery == HeroMessageDelivery.Immediate;
            if (deliveryMatchesImmediate)
            {
                this.Deliver(message);
                continue;
            }
            var cannotReadFrame = !this.appliedActions.Add((message.CasterGuid, message.EventId))
                || string.Equals(message.CasterGuid, this.localGuid, StringComparison.Ordinal)
                || frame.ServerTimeMs - message.ServerTimeMs > MAX_EVENT_AGE_MS;
            if (cannotReadFrame)
            {
                continue;
            }
            this.timeline.Enqueue(message, message.ServerTimeMs + SnapshotTiming.INTERPOLATION_DELAY_MS);
        }
    }

    internal void Tick(long nowMs)
    {
        if (!this.disposed)
        {
            this.timeline.Drain(nowMs, this.Deliver);
        }
    }

    private void Deliver(HeroEventMessage message)
    {
        var disposedOrMessageEpochDiffersFromLastEpoch = this.disposed || message.Epoch != this.lastEpoch;
        if (disposedOrMessageEpochDiffersFromLastEpoch)
        {
            return;
        }
        try
        {
            this.receiver.Receive(message.TypeId, message.Payload, message);
        }
        catch (Exception exception)
        {
            Logger.Warning(exception, "Hero message delivery failed: caster={Caster} event={EventId} type={TypeId}",
                message.CasterGuid, message.EventId, message.TypeId);
        }
    }

    private void Clear()
    {
        this.timeline.Clear();
        this.appliedActions.Clear();
    }

    public void Dispose()
    {
        this.disposed = true;
        this.heroes.HeroRemoved -= this.timeline.RemoveHero;
        this.receiver.Dispose();
        this.Clear();
    }
}
