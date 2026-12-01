namespace DeadCellsMultiplayerX.Contracts.Protocol;

public static class ProtocolVersion
{
    public const int Major = 4;

    public const int Minor = 4;

    public const uint RequiredCapabilities = (uint)(
        ProtocolCapabilities.MechanismHeroMessages
        | ProtocolCapabilities.ServerShieldState
        | ProtocolCapabilities.ReliableHeroCommands
        | ProtocolCapabilities.AuthoritativeLootMagnet
        | ProtocolCapabilities.AuthoritativeRoomEquipment
        | ProtocolCapabilities.ItemDropReplication);

    public const uint SupportedCapabilities = (uint)(
        ProtocolCapabilities.MechanismHeroMessages
        | ProtocolCapabilities.ServerShieldState
        | ProtocolCapabilities.ReliableHeroCommands
        | ProtocolCapabilities.AuthoritativeLootMagnet
        | ProtocolCapabilities.AuthoritativeRoomEquipment
        | ProtocolCapabilities.ItemDropReplication);

    public static string Describe()
        => $"{Major}.{Minor}";
}

[Flags]
public enum ProtocolCapabilities : uint
{
    None = 0,

    MechanismHeroMessages = 1u << 3,

    ServerShieldState = 1u << 1,

    ReliableHeroCommands = 1u << 2,

    AuthoritativeLootMagnet = 1u << 4,
    AuthoritativeRoomEquipment = 1u << 5,
    ItemDropReplication = 1u << 6,
}
