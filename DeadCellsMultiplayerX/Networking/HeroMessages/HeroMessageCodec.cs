namespace DeadCellsMultiplayerX.Networking.HeroMessages;

using System.Globalization;
using System.Text;
using MessagePack;
using MessagePack.Resolvers;

internal sealed class HeroMessageCodec
{
    private const string CATALOG_NOT_SEALED = "Seal the message catalog before creating a codec.";
    private const string DISALLOWED_DIRECTION = "Message {0} is not allowed in direction {1}.";
    private const string INVALID_PAYLOAD = "Expected exactly one non-null hero message payload.";
    private const string INVALID_PAYLOAD_SIZE = "Message {0} payload size {1} is outside its limit.";

    private static readonly CompositeFormat DisallowedDirectionFormat = CompositeFormat.Parse(DISALLOWED_DIRECTION);
    private static readonly CompositeFormat InvalidPayloadSizeFormat = CompositeFormat.Parse(INVALID_PAYLOAD_SIZE);

    private static readonly MessagePackSerializerOptions Options = MessagePackSerializerOptions.Standard
        .WithResolver(StandardResolver.Instance)
        .WithSecurity(MessagePackSecurity.UntrustedData.WithMaximumObjectGraphDepth(64));

    private readonly HeroMessageCatalog catalog;

    public HeroMessageCodec(HeroMessageCatalog catalog)
    {
        if (!catalog.IsSealed)
        {
            throw new ArgumentException(CATALOG_NOT_SEALED, nameof(catalog));
        }

        this.catalog = catalog;
    }

    public (uint TypeId, byte[] Payload) Encode<TData>(TData data, HeroMessageDirection direction)
        where TData : class
    {
        var definition = this.catalog.Get<TData>();
        HeroMessageCatalog.ValidateDirection(direction);
        var directionDiffersFromExpectedDirection = definition.Direction != direction;
        if (directionDiffersFromExpectedDirection)
        {
            throw new InvalidDataException(
                string.Format(CultureInfo.InvariantCulture, DisallowedDirectionFormat, definition.TypeId, direction));
        }

        var payload = MessagePackSerializer.Serialize(data, Options);
        ValidatePayloadSize(definition, payload.Length);
        return (definition.TypeId, payload);
    }


    internal static TData DecodePayload<TData>(HeroMessageDefinition definition, ReadOnlyMemory<byte> payload)
        where TData : class
    {
        ValidatePayloadSize(definition, payload.Length);
        var reader = new MessagePackReader(payload);
        var data = MessagePackSerializer.Deserialize<TData>(ref reader, Options);
        if (data == null || !reader.End)
        {
            throw new InvalidDataException(INVALID_PAYLOAD);
        }

        return data;
    }

    private static void ValidatePayloadSize(HeroMessageDefinition definition, int size)
    {
        var cannotValidatePayloadSize = size <= 0 || size > definition.MaxPayloadBytes;
        if (cannotValidatePayloadSize)
        {
            throw new InvalidDataException(
                string.Format(CultureInfo.InvariantCulture, InvalidPayloadSizeFormat, definition.TypeId, size));
        }
    }
}
