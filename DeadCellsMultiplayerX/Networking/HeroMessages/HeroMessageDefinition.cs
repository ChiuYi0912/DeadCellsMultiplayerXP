namespace DeadCellsMultiplayerX.Networking.HeroMessages;

internal sealed class HeroMessageDefinition(
    uint typeId,
    Type dataType,
    HeroMessageDirection direction,
    ushort schemaVersion,
    int maxPayloadBytes,
    HeroMessageDelivery delivery)
{
    public uint TypeId { get; } = typeId;
    public Type DataType { get; } = dataType;
    public HeroMessageDirection Direction { get; } = direction;
    public ushort SchemaVersion { get; } = schemaVersion;
    public int MaxPayloadBytes { get; } = maxPayloadBytes;
    public HeroMessageDelivery Delivery { get; } = delivery;
}
