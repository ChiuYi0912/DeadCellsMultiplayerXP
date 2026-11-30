namespace DeadCellsMultiplayerX.Networking.HeroMessages;

using System.Security.Cryptography;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Loot;
using MessagePack;

internal sealed class HeroMessageCatalog
{
    public const int DefaultMaxPayloadBytes = 64 * 1024;

    private readonly Dictionary<uint, Definition> byId = [];
    private readonly Dictionary<Type, Definition> byType = [];
    private string? fingerprint;

    public bool IsSealed => this.fingerprint != null;
    public string Fingerprint => this.fingerprint
        ?? throw new InvalidOperationException("Seal the message catalog before reading its fingerprint.");
    public IEnumerable<Definition> Definitions => this.byId.Values;

    public static HeroMessageCatalog CreateDefault()
    {
        var catalog = new HeroMessageCatalog();
        catalog.Register<WeaponExecuteData>(HeroMessageIds.WeaponExecute, HeroMessageDirection.ClientToServer);
        catalog.Register<SkillUseData>(HeroMessageIds.SkillUse, HeroMessageDirection.ClientToServer);
        catalog.Register<ShieldControlData>(HeroMessageIds.ShieldControl, HeroMessageDirection.ClientToServer);
        catalog.Register<BowReleaseData>(HeroMessageIds.BowRelease, HeroMessageDirection.ClientToServer);
        catalog.Register<LootPickupData>(HeroMessageIds.LootPickup, HeroMessageDirection.ClientToServer, maxPayloadBytes: 32);
        catalog.Register<MobLootRequestData>(HeroMessageIds.MobLootRequest, HeroMessageDirection.ClientToServer, maxPayloadBytes: 32);
        catalog.Register<GoldNuggetRequestData>(HeroMessageIds.GoldNuggetRequest, HeroMessageDirection.ClientToServer, maxPayloadBytes: 32);
        catalog.Register<CommandResultData>(HeroMessageIds.CommandResult, HeroMessageDirection.ServerToClient);
        catalog.Register<WeaponExecutedData>(HeroMessageIds.WeaponExecuted, HeroMessageDirection.ServerToClient,
            delivery: HeroMessageDelivery.PresentationTimeline);
        catalog.Register<SkillUsedData>(HeroMessageIds.SkillUsed, HeroMessageDirection.ServerToClient,
            delivery: HeroMessageDelivery.PresentationTimeline);
        catalog.Register<ShieldControlledData>(HeroMessageIds.ShieldControlled, HeroMessageDirection.ServerToClient,
            delivery: HeroMessageDelivery.PresentationTimeline);
        catalog.Register<ShieldBlockData>(HeroMessageIds.ShieldBlock, HeroMessageDirection.ServerToClient,
            delivery: HeroMessageDelivery.PresentationTimeline);
        catalog.Register<BowReleasedData>(HeroMessageIds.BowReleased, HeroMessageDirection.ServerToClient,
            delivery: HeroMessageDelivery.PresentationTimeline);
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
            throw new InvalidOperationException("The message catalog is sealed.");
        }

        ArgumentOutOfRangeException.ThrowIfZero(typeId);
        ArgumentOutOfRangeException.ThrowIfZero(schemaVersion);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPayloadBytes);
        ValidateDirection(direction);
        if (delivery is not (HeroMessageDelivery.Immediate or HeroMessageDelivery.PresentationTimeline))
        {
            throw new ArgumentOutOfRangeException(nameof(delivery));
        }

        if (direction == HeroMessageDirection.ClientToServer && delivery != HeroMessageDelivery.Immediate)
        {
            throw new ArgumentException("Client commands cannot use the presentation timeline.", nameof(delivery));
        }

        var dataType = typeof(TData);
        if (dataType.IsAbstract || !Attribute.IsDefined(dataType, typeof(MessagePackObjectAttribute)))
        {
            throw new ArgumentException("Message data must be a concrete MessagePackObject type.", nameof(TData));
        }

        if (this.byId.ContainsKey(typeId) || this.byType.ContainsKey(dataType))
        {
            throw new ArgumentException($"Duplicate message registration: {typeId}, {dataType.Name}.");
        }

        var definition = new Definition(typeId, dataType, direction, schemaVersion, maxPayloadBytes, delivery);
        this.byId.Add(typeId, definition);
        this.byType.Add(dataType, definition);
    }

    public void Seal()
    {
        if (this.IsSealed)
        {
            return;
        }

        if (this.byId.Count == 0)
        {
            throw new InvalidOperationException("Cannot seal an empty message catalog.");
        }

        // Canonical metadata: ascending TypeId, little-endian id/version/direction/delivery/limit.
        // CLR names are intentionally excluded; schema changes must increment SchemaVersion.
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

    public Definition Get<TData>() where TData : class
        => this.byType.TryGetValue(typeof(TData), out var definition)
            ? definition
            : throw new InvalidOperationException($"Unregistered message data type: {typeof(TData).Name}.");

    public Definition Get(uint typeId)
        => this.TryGet(typeId, out var definition)
            ? definition
            : throw new InvalidDataException($"Unknown hero message TypeId: {typeId}.");

    public bool TryGet(uint typeId, out Definition definition) => this.byId.TryGetValue(typeId, out definition!);

    internal static void ValidateDirection(HeroMessageDirection direction)
    {
        if (direction is not (HeroMessageDirection.ClientToServer or HeroMessageDirection.ServerToClient))
        {
            throw new ArgumentOutOfRangeException(nameof(direction));
        }
    }

    internal sealed class Definition(
        uint typeId, Type dataType, HeroMessageDirection direction, ushort schemaVersion, int maxPayloadBytes,
        HeroMessageDelivery delivery)
    {
        public uint TypeId { get; } = typeId;
        public Type DataType { get; } = dataType;
        public HeroMessageDirection Direction { get; } = direction;
        public ushort SchemaVersion { get; } = schemaVersion;
        public int MaxPayloadBytes { get; } = maxPayloadBytes;
        public HeroMessageDelivery Delivery { get; } = delivery;
    }
}
