namespace DeadCellsMultiplayerX.Server.World;

using dc.pr;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Loot;
using DeadCellsMultiplayerX.Server.World.Mobs.Behavior;
using DeadCellsMultiplayerX.Server.World.Mobs.Combat;
using DeadCellsMultiplayerX.Server.World.Replication.Areas;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using DeadCellsMultiplayerX.Server.World.Replication.Frames;

/// <summary>
/// 只组装、初始化、调度和销毁世界内的 Actor 组件。
/// Hook 和内部状态由组件管理，不经过此管理器转发。
/// </summary>
internal sealed class ServerActorRuntime : Disposable
{
    private readonly ServerHeroComponent heroes;
    private readonly ServerMobRuntime mobs;
    private readonly List<ServerActorComponent> components = [];
    private readonly ServerActorComponent[] tickOrder = [];

    public ServerActorRuntime(ServerHeroManager heroes, ClientFrameCollector frames, ServerEntityRegistry entities,
        ServerEntityHistory history, Func<long> getTime, Func<int> getEpoch, ServerLootRuntime loot)
    {
        try
        {
            var aggro = new ServerAggroManager(heroes, entities, () => Game.Class.ME);
            this.components.Add(aggro);
            this.heroes = new ServerHeroComponent(heroes, frames, entities, history, getTime, aggro, loot);
            this.components.Add(this.heroes);
            this.mobs = new ServerMobRuntime(entities, getEpoch, getTime, heroes, aggro);
            this.components.Add(this.mobs);
            // 构造按依赖顺序；每帧先同步 Hero，再校验目标并推进 Mob。
            this.tickOrder = [this.heroes, aggro, this.mobs];
        }
        catch
        {
            // 业务组件组装失败时释放已创建的组件。
            this.Dispose();
            throw;
        }
    }

    /// <summary>把组件直接接入组帧器；管理器不参与事件的读取或消费。</summary>
    public WorldFrameBuilder CreateFrameBuilder(ClientFrameCollector frames, EntityFrameBuilder entities,
        ServerLevelAreaAffectRegistry areaAffects, Func<List<LootAward>> collectLootAwards,
        Func<List<GoldNuggetPosition>> collectBrokenGoldNuggets)
    {
        ObjectDisposedException.ThrowIf(this.IsDisposed, this);
        return new WorldFrameBuilder(frames, entities, this.heroes, this.mobs, areaAffects,
            collectLootAwards, collectBrokenGoldNuggets);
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
            // 原生调用可能重入世界销毁，不能继续推进后续组件。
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
}
