namespace DeadCellsMultiplayerX.Server.Session.World.Loot;

internal static class LootShares
{
    public static int AmountFor(int amount, int count, int index, int firstRemainder)
        => (amount / count) + ((index - firstRemainder + count) % count < amount % count ? 1 : 0);

    public static int AdvanceRemainder(int firstRemainder, int count, int distributedRemainders)
        => (firstRemainder + distributedRemainders) % count;
}
