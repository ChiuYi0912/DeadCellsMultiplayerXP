namespace DeadCellsMultiplayerX.Gameplay.Mobs;

using dc;
using dc.en;
using dc.en.inter;
using dc.pr;
using DeadCellsMultiplayerX.Gameplay.Loot;

internal sealed class MobDeathContext(Mob mob)
{
    private (DropCapture<Entity> Capture, Action<Entity> OnCreated)? lootDrops;
    private (DropCapture<ItemDrop> Capture, Action<ItemDrop> OnCreated)? equipmentDrops;

    public Mob Mob { get; } = mob;
    internal (Game? Game, Hero? Hero) HeroContext { get; private set; }
    internal Action<Level?, int>? CompleteDropQueue { get; private set; }

    public void UseHeroContext((Game? Game, Hero? Hero) context) => this.HeroContext = context;

    public void DiscardQueuedDrops() => this.CompleteDropQueue = DelayedLoot.RemoveFrom;

    public void SpawnQueuedDrops() => this.CompleteDropQueue = DelayedLoot.SpawnFrom;

    public void CaptureLootDrops(DropCapture<Entity> capture, Action<Entity> onCreated)
        => this.lootDrops = (capture, onCreated);

    public void CaptureEquipmentDrops(DropCapture<ItemDrop> capture, Action<ItemDrop> onCreated)
        => this.equipmentDrops = (capture, onCreated);

    internal DropCapture<Entity>.Scope? BeginLootCapture() => this.BeginCapture(this.lootDrops);

    internal DropCapture<ItemDrop>.Scope? BeginEquipmentCapture() => this.BeginCapture(this.equipmentDrops);

    private DropCapture<TDrop>.Scope? BeginCapture<TDrop>(
        (DropCapture<TDrop> Capture, Action<TDrop> OnCreated)? drops) where TDrop : Entity
    {
        if (!drops.HasValue)
        {
            return null;
        }

        var (capture, onCreated) = drops.Value;
        return capture.Begin(this.Mob._level, onCreated);
    }
}
