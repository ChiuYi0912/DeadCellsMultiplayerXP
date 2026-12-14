namespace DeadCellsMultiplayerX.Networking.HeroMessages;

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Loot;
using MessagePack;

internal sealed class HeroMessageCatalog
{
    public const int DefaultMaxPayloadBytes = 64 * 1024;

    private const string CATALOG_NOT_SEALED = "Seal the message catalog before reading its fingerprint.";
    private const string CATALOG_SEALED = "The message catalog is sealed.";
    private const string EMPTY_CATALOG = "Cannot seal an empty message catalog.";
    private const string INVALID_TYPE_ID = "The message type ID must be greater than zero.";
    private const string INVALID_SCHEMA_VERSION = "The message schema version must be greater than zero.";
    private const string INVALID_PAYLOAD_LIMIT = "The maximum payload size must be greater than zero.";
    private const string INVALID_DIRECTION = "Unknown hero message direction.";
    private const string INVALID_DELIVERY = "Unknown hero message delivery.";
    private const string CLIENT_TIMELINE_DELIVERY = "Client commands cannot use the presentation timeline.";
    private const string INVALID_DATA_TYPE = "Message data must be a concrete MessagePackObject type.";
    private const string DUPLICATE_REGISTRATION = "Duplicate message registration: {0}, {1}.";
    private const string UNREGISTERED_DATA_TYPE = "Unregistered message data type: {0}.";

    private static readonly CompositeFormat DuplicateRegistrationFormat = CompositeFormat.Parse(DUPLICATE_REGISTRATION);
    private static readonly CompositeFormat UnregisteredDataTypeFormat = CompositeFormat.Parse(UNREGISTERED_DATA_TYPE);

    private readonly Dictionary<uint, HeroMessageDefinition> byId = [];
    private readonly Dictionary<Type, HeroMessageDefinition> byType = [];
    private string? fingerprint;

    public bool IsSealed => this.fingerprint != null;
    public string Fingerprint
    {
        get
        {
            if (this.fingerprint == null)
            {
                throw new InvalidOperationException(CATALOG_NOT_SEALED);
            }

            return this.fingerprint;
        }
    }
    public IEnumerable<HeroMessageDefinition> Definitions => this.byId.Values;

    public static HeroMessageCatalog CreateDefault()
    {
        var catalog = new HeroMessageCatalog();
        catalog.Register<WeaponExecuteData>(HeroMessageIds.WeaponExecute, HeroMessageDirection.ClientToServer);
        catalog.Register<SkillUseData>(HeroMessageIds.SkillUse, HeroMessageDirection.ClientToServer);
        catalog.Register<ShieldControlData>(HeroMessageIds.ShieldControl, HeroMessageDirection.ClientToServer);
        catalog.Register<BowReleaseData>(HeroMessageIds.BowRelease, HeroMessageDirection.ClientToServer);
        catalog.Register<HeroActionCancelledData>(HeroMessageIds.HeroActionCancelled, HeroMessageDirection.ClientToServer, maxPayloadBytes: 32);
        catalog.Register<MobAttackResultData>(HeroMessageIds.MobAttackResult, HeroMessageDirection.ClientToServer, maxPayloadBytes: 64);
        catalog.Register<MobKillReportData>(HeroMessageIds.MobKillReport, HeroMessageDirection.ClientToServer, maxPayloadBytes: 32);
        catalog.Register<MobDamageReportData>(HeroMessageIds.MobDamageReport, HeroMessageDirection.ClientToServer, maxPayloadBytes: 32);
        catalog.Register<MobAttackObservedData>(HeroMessageIds.ObservedMobAttack, HeroMessageDirection.ServerToClient,
            maxPayloadBytes: 64, delivery: HeroMessageDelivery.PresentationTimeline);
        catalog.Register<ItemDropPickupData>(HeroMessageIds.ItemDropPickup, HeroMessageDirection.ClientToServer,
            schemaVersion: 3, maxPayloadBytes: 32);
        catalog.Register<GoldNuggetRequestData>(HeroMessageIds.GoldNuggetRequest, HeroMessageDirection.ClientToServer, maxPayloadBytes: 32);
        catalog.Register<DoorStateReportData>(HeroMessageIds.DoorStateReport, HeroMessageDirection.ClientToServer,
            schemaVersion: 3, maxPayloadBytes: 256);
        catalog.Register<CommandResultData>(HeroMessageIds.CommandResult, HeroMessageDirection.ServerToClient);
        catalog.Register<WeaponExecutedData>(HeroMessageIds.WeaponExecuted, HeroMessageDirection.ServerToClient,
            delivery: HeroMessageDelivery.PresentationTimeline);
        catalog.Register<ShieldControlledData>(HeroMessageIds.ShieldControlled, HeroMessageDirection.ServerToClient,
            delivery: HeroMessageDelivery.PresentationTimeline);
        catalog.Register<BowReleasedData>(HeroMessageIds.BowReleased, HeroMessageDirection.ServerToClient,
            delivery: HeroMessageDelivery.PresentationTimeline);
        catalog.Register<HeroVisualEffectData>(HeroMessageIds.VisualEffect, HeroMessageDirection.ServerToClient,
            schemaVersion: 4, maxPayloadBytes: 1024, delivery: HeroMessageDelivery.PresentationTimeline);
        catalog.Seal();
        return catalog;
    }

    public void Register<TData>(
        uint typeId,
        HeroMessageDirection direction,
        ushort schemaVersion = 1,
        int maxPayloadBytes = DefaultMaxPayloadBytes,
        HeroMessageDelivery delivery = HeroMessageDelivery.Immediate)
        where TData : class
    {
        if (this.IsSealed)
        {
            throw new InvalidOperationException(CATALOG_SEALED);
        }

        var typeIdIsZero = typeId == 0;
        if (typeIdIsZero)
        {
            throw new ArgumentOutOfRangeException(nameof(typeId), typeId, INVALID_TYPE_ID);
        }

        var schemaVersionIsZero = schemaVersion == 0;
        if (schemaVersionIsZero)
        {
            throw new ArgumentOutOfRangeException(nameof(schemaVersion), schemaVersion, INVALID_SCHEMA_VERSION);
        }

        var maxPayloadBytesIsNonpositive = maxPayloadBytes <= 0;
        if (maxPayloadBytesIsNonpositive)
        {
            throw new ArgumentOutOfRangeException(nameof(maxPayloadBytes), maxPayloadBytes, INVALID_PAYLOAD_LIMIT);
        }

        ValidateDirection(direction);
        var deliveryMatchesRange = delivery is not (HeroMessageDelivery.Immediate or HeroMessageDelivery.PresentationTimeline);
        if (deliveryMatchesRange)
        {
            throw new ArgumentOutOfRangeException(nameof(delivery), delivery, INVALID_DELIVERY);
        }

        var requiresClientCommandDelivery = direction == HeroMessageDirection.ClientToServer && delivery != HeroMessageDelivery.Immediate;
        if (requiresClientCommandDelivery)
        {
            throw new ArgumentException(CLIENT_TIMELINE_DELIVERY, nameof(delivery));
        }

        var dataType = typeof(TData);
        var isAbstractOrIsNotDefined = dataType.IsAbstract || !Attribute.IsDefined(dataType, typeof(MessagePackObjectAttribute));
        if (isAbstractOrIsNotDefined)
        {
            throw new ArgumentException(INVALID_DATA_TYPE, nameof(TData));
        }

        var containsTypeIdOrContainsDataType = this.byId.ContainsKey(typeId) || this.byType.ContainsKey(dataType);
        if (containsTypeIdOrContainsDataType)
        {
            throw new ArgumentException(
                string.Format(CultureInfo.InvariantCulture, DuplicateRegistrationFormat, typeId, dataType.Name));
        }

        var definition = new HeroMessageDefinition(typeId, dataType, direction, schemaVersion, maxPayloadBytes, delivery);
        this.byId.Add(typeId, definition);
        this.byType.Add(dataType, definition);
    }

    public void Seal()
    {
        if (this.IsSealed)
        {
            return;
        }

        var byIdIsEmpty = this.byId.Count == 0;
        if (byIdIsEmpty)
        {
            throw new InvalidOperationException(EMPTY_CATALOG);
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (var definition in this.Definitions.OrderBy(definition => definition.TypeId))
        {
            writer.Write(definition.TypeId);
            writer.Write(definition.SchemaVersion);
            writer.Write((byte)definition.Direction);
            writer.Write((byte)definition.Delivery);
            writer.Write(definition.MaxPayloadBytes);
        }

        writer.Flush();
        this.fingerprint = Convert.ToHexString(SHA256.HashData(stream.ToArray()));
    }

    public HeroMessageDefinition Get<TData>() where TData : class
    {
        if (!this.byType.TryGetValue(typeof(TData), out var definition))
        {
            throw new InvalidOperationException(
                string.Format(CultureInfo.InvariantCulture, UnregisteredDataTypeFormat, typeof(TData).Name));
        }

        return definition;
    }

    public bool TryGet(uint typeId, [NotNullWhen(true)] out HeroMessageDefinition? definition)
        => this.byId.TryGetValue(typeId, out definition);

    internal static void ValidateDirection(HeroMessageDirection direction)
    {
        var directionMatchesRange = direction is not (HeroMessageDirection.ClientToServer or HeroMessageDirection.ServerToClient);
        if (directionMatchesRange)
        {
            throw new ArgumentOutOfRangeException(nameof(direction), direction, INVALID_DIRECTION);
        }
    }
}
