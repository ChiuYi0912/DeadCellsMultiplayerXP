namespace DeadCellsMultiplayerX.Gameplay.Serialization;

using dc.en.inter;
using dc.level;
using dc.tool;
using DeadCellsMultiplayerX.Gameplay.Serialization.Data;
using MessagePack;
using MessagePack.Resolvers;

public static class GameDataSerializer
{

    private static readonly MessagePackSerializerOptions Options =
        MessagePackSerializerOptions.Standard
            .WithSecurity(MessagePackSecurity.UntrustedData)
            .WithResolver(
                CompositeResolver.Create(
                    [
                        new H3DVectorFormatter(),
                        new H3DTextureFormatter(),
                        new HxbitMessagePackFormatter<Mob>(Mob.Class, Mob.Class.__clid),
                        new HxbitMessagePackFormatter<InventItem>(InventItem.Class, InventItem.Class.__clid),
                        new HxbitMessagePackFormatter<Door>(),
                    ],
                    [
                        ContractlessStandardResolver.Instance,
                        HaxeFallbackResolver.Instance,
                    ]
                )
            );

    public static byte[] Serialize<T>(T? obj) => MessagePackSerializer.Serialize(obj, Options);

    public static T? Deserialize<T>(byte[] data) => MessagePackSerializer.Deserialize<T>(data, Options);
}
