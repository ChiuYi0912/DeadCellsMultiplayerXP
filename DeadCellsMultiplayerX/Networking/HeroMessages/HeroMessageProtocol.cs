namespace DeadCellsMultiplayerX.Networking.HeroMessages;

internal static class HeroMessageProtocol
{
    public static HeroMessageCatalog Catalog { get; } = HeroMessageCatalog.CreateDefault();
    public static HeroMessageCodec Codec { get; } = new(Catalog);
}
