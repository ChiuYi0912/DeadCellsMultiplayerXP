namespace DeadCellsMultiplayerX.Server.Session.Native.Levels;

using DeadCellsMultiplayerX.Server.Session.World.Heroes;

internal sealed class ServerDoorKeys
{
    private readonly Dictionary<(string Player, string Key), int> counts = [];

    public void Grant(string player, string key, int count)
        => this.counts[(player, key)] = this.counts.GetValueOrDefault((player, key)) + count;

    public bool TryConsume(ServerHero actor, dc.String key)
    {
        var ownerKey = (actor.OwnerGuid, key.ToString());
        var count = this.counts.GetValueOrDefault(ownerKey);
        var countIsNonpositive = count <= 0;
        if (countIsNonpositive)
        {
            return false;
        }

        var countMatches1 = count == 1;
        if (countMatches1)
        {
            this.counts.Remove(ownerKey);
        }
        else
        {
            this.counts[ownerKey] = count - 1;
        }

        actor.Hero.inventory.removeOne(key);
        return true;
    }
}
