namespace DeadCellsMultiplayerX.Client.World.Mobs.Replication;

using DeadCellsMultiplayerX.Contracts.HeroMessages;

internal sealed class PendingMobDamage(MobDamageReportData report, long actionId)
{
    public MobDamageReportData Report { get; } = report;
    public long ActionId { get; } = actionId;
    public long CommandId { get; set; }
}
