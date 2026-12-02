namespace DeadCellsMultiplayerX.Engine.Adapters.Mobs.Death;

using dc;
using dc.en;
using dc.en.inter;
using dc.pr;
using DeadCellsMultiplayerX.Engine.Adapters.Entities;

internal sealed class MobDeathContext(Mob mob)
{
    private (NativeDropCapture<Entity> Capture, Action<Entity> OnCreated)? lootDrops;
    private (NativeDropCapture<ItemDrop> Capture, Action<ItemDrop> OnCreated)? equipmentDrops;

    public Mob Mob { get; } = mob;
    internal (Game? Game, Hero? Hero) HeroContext { get; private set; }
    internal Action<Level?, int>? CompleteDropQueue { get; private set; }

    public void UseHeroContext((Game? Game, Hero? Hero) context) => this.HeroContext = context;

    public void DiscardQueuedDrops() => this.CompleteDropQueue = NativeDropQueue.RemoveFrom;

    public void SpawnQueuedDrops() => this.CompleteDropQueue = NativeDropQueue.SpawnFrom;

    public void CaptureLootDrops(NativeDropCapture<Entity> capture, Action<Entity> onCreated)
        => this.lootDrops = (capture, onCreated);

    public void CaptureEquipmentDrops(NativeDropCapture<ItemDrop> capture, Action<ItemDrop> onCreated)
        => this.equipmentDrops = (capture, onCreated);

    internal NativeDropCapture<Entity>.Scope? BeginLootCapture() => this.BeginCapture(this.lootDrops);

    internal NativeDropCapture<ItemDrop>.Scope? BeginEquipmentCapture() => this.BeginCapture(this.equipmentDrops);

    private NativeDropCapture<TDrop>.Scope? BeginCapture<TDrop>(
        (NativeDropCapture<TDrop> Capture, Action<TDrop> OnCreated)? drops) where TDrop : Entity
    {
        if (!drops.HasValue)
        {
            return null;
        }

        var (capture, onCreated) = drops.Value;
        return capture.Begin(this.Mob._level, onCreated);
    }
}
