namespace DeadCellsMultiplayerX.Contracts.Protocol;

public static class ProtocolVersion
{
    public const int Major = 6;

    public const int Minor = 10;

    public const uint RequiredCapabilities = (uint)(
        ProtocolCapabilities.MechanismHeroMessages
        | ProtocolCapabilities.ClientMobHitAuthority
        | ProtocolCapabilities.ReliableHeroCommands
        | ProtocolCapabilities.AuthoritativeLootMagnet
        | ProtocolCapabilities.AuthoritativeRoomEquipment
        | ProtocolCapabilities.ItemDropReplication
        | ProtocolCapabilities.AuthoritativeMobDrops
        | ProtocolCapabilities.ClientHeroCombatVisuals
        | ProtocolCapabilities.InfectionMobReplacement
        | ProtocolCapabilities.ClientHeroMobDamage
        | ProtocolCapabilities.AuthoritativeDoors
        | ProtocolCapabilities.HxbitDoorSpawns);

    public const uint SupportedCapabilities = (uint)(
        ProtocolCapabilities.MechanismHeroMessages
        | ProtocolCapabilities.ClientMobHitAuthority
        | ProtocolCapabilities.ReliableHeroCommands
        | ProtocolCapabilities.AuthoritativeLootMagnet
        | ProtocolCapabilities.AuthoritativeRoomEquipment
        | ProtocolCapabilities.ItemDropReplication
        | ProtocolCapabilities.AuthoritativeMobDrops
        | ProtocolCapabilities.ClientHeroCombatVisuals
        | ProtocolCapabilities.InfectionMobReplacement
        | ProtocolCapabilities.ClientHeroMobDamage
        | ProtocolCapabilities.AuthoritativeDoors
        | ProtocolCapabilities.HxbitDoorSpawns);

    public static string Describe()
        => $"{Major}.{Minor}";
}

[Flags]
public enum ProtocolCapabilities : uint
{
    None = 0,

    MechanismHeroMessages = 1u << 3,

    ClientMobHitAuthority = 1u << 1,

    ReliableHeroCommands = 1u << 2,

    AuthoritativeLootMagnet = 1u << 4,
    AuthoritativeRoomEquipment = 1u << 5,
    ItemDropReplication = 1u << 6,
    AuthoritativeMobDrops = 1u << 7,
    ClientHeroCombatVisuals = 1u << 8,
    InfectionMobReplacement = 1u << 9,
    ClientHeroMobDamage = 1u << 10,
    AuthoritativeDoors = 1u << 11,
    HxbitDoorSpawns = 1u << 12,
}
