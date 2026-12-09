namespace DeadCellsMultiplayerX.Server.World.Actors;

using dc.pr;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Server.World.Doors;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Items;
using DeadCellsMultiplayerX.Server.World.Loot;
using DeadCellsMultiplayerX.Server.World.Mobs;
using DeadCellsMultiplayerX.Server.World.Mobs.Combat;
using DeadCellsMultiplayerX.Server.World.Replication.Areas;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using DeadCellsMultiplayerX.Server.World.Replication.Frames;

internal sealed class ServerActorRuntime : Disposable
{
    private readonly ServerHeroComponent heroes;
    private readonly ServerMobRuntime mobs;
    private readonly List<ServerActorComponent> components = [];
    private readonly ServerActorComponent[] tickOrder = [];

    public ServerActorRuntime(ServerHeroManager heroes, ClientFrameCollector frames, ServerEntityRegistry entities,
        Func<long> getTime, Func<int> getEpoch, ServerLootRuntime loot, ServerItemDropHandler itemDrops,
        ServerDoorEntityHandler doors)
    {
        var threat = new ServerMobThreat(heroes, entities, () => Game.Class.ME, getTime);
        this.components.Add(threat);
        var aggro = new ServerAggroManager(heroes, threat, () => Game.Class.ME);
        this.components.Add(aggro);
        this.mobs = new ServerMobRuntime(entities, getEpoch, getTime, heroes, aggro);
        this.heroes = new ServerHeroComponent(heroes, frames, entities, getTime, aggro, loot, itemDrops, doors,
            this.mobs.RecordAttackResult, this.mobs.InfectionRespawner);
        this.components.Add(this.heroes);
        this.components.Add(this.mobs);
        this.tickOrder = [this.heroes, threat, this.mobs];
    }

    public WorldFrameBuilder CreateFrameBuilder(ClientFrameCollector frames, EntityFrameBuilder entities,
        ServerLevelAreaAffectRegistry areaAffects, Func<List<PickupAward<LootPickedUpData>>> collectLootAwards,
        Func<List<GoldNuggetPosition>> collectBrokenGoldNuggets,
        Func<List<PickupAward<ItemDropPickedUpData>>> collectItemDropAwards)
    {
        ObjectDisposedException.ThrowIf(this.IsDisposed, this);
        return new WorldFrameBuilder(frames, entities, this.heroes, this.mobs, areaAffects,
            collectLootAwards, collectBrokenGoldNuggets, collectItemDropAwards);
    }

    public void BeginEpoch(int epoch)
    {
        ObjectDisposedException.ThrowIf(this.IsDisposed, this);
        foreach (var component in this.components)
        {
            if (this.IsDisposed)
            {
                return;
            }

            component.BeginEpoch(epoch);
        }
    }

    public void Tick(long nowMs)
    {
        foreach (var component in this.tickOrder)
        {
            if (this.IsDisposed)
            {
                return;
            }

            component.Tick(nowMs);
        }
    }

    protected override void MyDispose()
    {
        for (var i = this.components.Count - 1; i >= 0; i--)
        {
            var component = this.components[i];
            this.DisposeSafely(component, component.GetType().Name);
        }
    }

    public void DumpHeroCommandJournal(TextWriter writer, int count) => this.heroes.DumpCommandJournal(writer, count);

    public Task<bool> QueueHeroCommands(string guid, HeroCommandMessage[] commands)
        => this.heroes.QueueCommands(guid, commands);
}
