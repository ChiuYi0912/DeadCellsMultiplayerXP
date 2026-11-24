namespace DeadCellsMultiplayerX.Networking.HeroMessages;

using MessagePack;
using MessagePack.Resolvers;

internal sealed class HeroMessageCodec
{
    private static readonly MessagePackSerializerOptions Options = MessagePackSerializerOptions.Standard
        .WithResolver(StandardResolver.Instance)
        .WithSecurity(MessagePackSecurity.UntrustedData.WithMaximumObjectGraphDepth(64));

    public HeroMessageCodec(HeroMessageCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (!catalog.IsSealed)
        {
            throw new ArgumentException("Seal the message catalog before creating a codec.", nameof(catalog));
        }

        this.Catalog = catalog;
    }

    public HeroMessageCatalog Catalog { get; }

    public (uint TypeId, byte[] Payload) Encode<TData>(TData data, HeroMessageDirection direction)
        where TData : class
    {
        ArgumentNullException.ThrowIfNull(data);
        var definition = this.Catalog.Get<TData>();
        ValidateDirection(definition, direction);

        var payload = MessagePackSerializer.Serialize(data, Options);
        ValidateSize(definition, payload.Length);
        return (definition.TypeId, payload);
    }

    public TData Decode<TData>(uint typeId, ReadOnlyMemory<byte> payload, HeroMessageDirection direction)
        where TData : class
    {
        var definition = this.Catalog.Get(typeId);
        ValidateDirection(definition, direction);
        if (definition.DataType != typeof(TData))
        {
            throw new InvalidDataException($"TypeId {typeId} does not represent {typeof(TData).Name}.");
        }

        ValidateSize(definition, payload.Length);
        var reader = new MessagePackReader(payload);
        var data = MessagePackSerializer.Deserialize<TData>(ref reader, Options);
        if (data == null || !reader.End)
        {
            throw new InvalidDataException("Expected exactly one non-null hero message payload.");
        }

        return data;
    }

    private static void ValidateDirection(HeroMessageCatalog.Definition definition, HeroMessageDirection direction)
    {
        HeroMessageCatalog.ValidateDirection(direction);
        if (definition.Direction != direction)
        {
            throw new InvalidDataException($"Message {definition.TypeId} is not allowed in direction {direction}.");
        }
    }

    private static void ValidateSize(HeroMessageCatalog.Definition definition, int size)
    {
        if (size <= 0 || size > definition.MaxPayloadBytes)
        {
            throw new InvalidDataException($"Message {definition.TypeId} payload size {size} is outside its limit.");
        }
    }
}
