namespace DeadCellsMultiplayerX.Contracts.Protocol;

public static class ProtocolVersion
{
    public const int Major = 4;

    public const int Minor = 1;

    public const uint RequiredCapabilities = (uint)(
        ProtocolCapabilities.MechanismHeroMessages
        | ProtocolCapabilities.ServerShieldState
        | ProtocolCapabilities.ReliableHeroCommands);

    public const uint SupportedCapabilities = (uint)(
        ProtocolCapabilities.MechanismHeroMessages
        | ProtocolCapabilities.ServerShieldState
        | ProtocolCapabilities.ReliableHeroCommands);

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
}
