namespace DeadCellsMultiplayerX.Server.World.Actors;

using DeadCellsMultiplayerX.Foundation.Lifecycle;

/// <summary>
/// 由 ServerActorRuntime 持有、随当前世界创建和销毁的组件。
/// </summary>
/// <remarks>
/// 生命周期入口由管理器在游戏主线程按依赖顺序调用，不自动注册全局事件。
/// 派生类通过构造函数接收外部依赖，并自行创建和持有内部对象。
/// 使用继承的 MyDispose 释放自己拥有的资源，不释放借用的依赖。
/// </remarks>
internal abstract class ServerActorComponent : Disposable
{
    /// <summary>
    /// 在组件装配完成后初始化或重置当前 epoch；此阶段不推进游戏帧。
    /// </summary>
    public void BeginEpoch(int epoch)
    {
        ObjectDisposedException.ThrowIf(this.IsDisposed, this);
        this.OnBeginEpoch(epoch);
    }

    /// <summary>
    /// 使用服务端毫秒时间推进组件；销毁期间及销毁后不再执行更新。
    /// </summary>
    public void Tick(long nowMs)
    {
        if (this.IsDisposed)
        {
            return;
        }

        this.OnTick(nowMs);
    }

    /// <summary>派生类按需重置其当前世界的状态。</summary>
    protected virtual void OnBeginEpoch(int epoch) { }

    /// <summary>派生类按需实现更新；异常交由管理器现有的上层边界处理。</summary>
    protected virtual void OnTick(long nowMs) { }
}
