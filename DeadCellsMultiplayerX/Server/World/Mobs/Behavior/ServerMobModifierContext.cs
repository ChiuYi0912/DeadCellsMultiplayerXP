namespace DeadCellsMultiplayerX.Server.World.Mobs.Behavior;

using dc.en;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Behavior;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Mobs.Combat;

/// <summary>
/// 服务端修改器绑定上下文与依赖注入入口
/// </summary>
internal sealed class ServerMobModifierContext(
    Mob mob,
    uint netId,
    long tick,
    ServerEntityRegistry entities,
    Func<int> getEpoch, Func<long> getTime,
    ServerHeroManager heroes,
    IServerMobAttackRouter attacks,
    IServerMobEventOutbox events) : IMobModifierContext
{

    /// <inheritdoc />
    public Mob Mob { get; } = mob;

    /// <inheritdoc />
    public uint NetId { get; } = netId;

    /// <inheritdoc />
    public Type MobType => this.Mob.GetType();

    /// <inheritdoc />
    public long Tick { get; } = tick;

    public ServerEntityRegistry Entities { get; } = entities;
    public int Epoch => getEpoch();
    public long CurrentTimeStamp => getTime();

    /// <summary>
    /// Ghost 队伍管理器。
    /// </summary>
    public ServerHeroManager Heroes { get; } = heroes;

    /// <summary>
    /// 服务端 mob 攻击释放路由。
    /// </summary>
    public IServerMobAttackRouter Attacks { get; } = attacks;

    /// <summary>
    /// 服务端 mob 事件总线。
    /// </summary>
    public IServerMobEventOutbox Events { get; } = events;

    /// <inheritdoc />
    public T GetService<T>() where T : class
    {
        if (typeof(T) == typeof(ServerEntityRegistry))
        {
            return (T)(object)this.Entities;
        }

        if (typeof(T) == typeof(ServerHeroManager))
        {
            return (T)(object)this.Heroes;
        }

        if (typeof(T) == typeof(IServerMobAttackRouter))
        {
            return (T)(object)this.Attacks;
        }

        if (typeof(T) == typeof(IServerMobEventOutbox))
        {
            return (T)(object)this.Events;
        }

        return null!;
    }
}
