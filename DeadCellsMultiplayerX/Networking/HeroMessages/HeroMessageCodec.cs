namespace DeadCellsMultiplayerX.Networking.HeroMessages;

using System.Globalization;
using System.Text;
using DeadCellsMultiplayerX.Engine.Utilities;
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
            Dialog.ReportError(new ArgumentException(CATALOG_NOT_SEALED, nameof(catalog)));
        }

        this.catalog = catalog;
    }

    public (uint TypeId, byte[] Payload) Encode<TData>(TData data, HeroMessageDirection direction)
        where TData : class
    {
        var definition = this.catalog.Get<TData>();
        HeroMessageCatalog.ValidateDirection(direction);
        if (definition.Direction != direction)
        {
            Dialog.ReportError(new InvalidDataException(
                string.Format(CultureInfo.InvariantCulture, DisallowedDirectionFormat, definition.TypeId, direction)));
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
            Dialog.ReportError(new InvalidDataException(INVALID_PAYLOAD));
        }

        return data;
    }

    private static void ValidatePayloadSize(HeroMessageDefinition definition, int size)
    {
        if (size <= 0 || size > definition.MaxPayloadBytes)
        {
            Dialog.ReportError(new InvalidDataException(
                string.Format(CultureInfo.InvariantCulture, InvalidPayloadSizeFormat, definition.TypeId, size)));
        }
    }
}
