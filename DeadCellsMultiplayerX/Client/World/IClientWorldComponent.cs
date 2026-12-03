namespace DeadCellsMultiplayerX.Client.World;

using DeadCellsMultiplayerX.Contracts.Snapshots;

/// <summary>由客户端世界在游戏线程驱动的组件。</summary>
/// <remarks>
/// 注册启用回调，注销停止回调。资源仍由创建组件的所有者负责释放；
/// <see cref="ClientWorld"/> 按原依赖顺序释放它创建的组件。
/// </remarks>
internal interface IClientWorldComponent : IDisposable
{
    /// <summary>在所有组件处理该世界帧之前执行需要立即处理的逻辑。</summary>
    void OnBeforeWorldFrame(WorldFrame frame) { }

    /// <summary>历史与静态快照缓存更新后，处理一帧有序世界快照。</summary>
    void OnWorldFrame(WorldFrame frame);

    /// <summary>使用当前同步时间，在接收器轮询补帧和基线前推进组件。</summary>
    void TickBeforeFrameReceiver(long nowMs) { }

    /// <summary>使用同一同步时间，在接收器完成本次轮询后推进组件。</summary>
    void TickAfterFrameReceiver(long nowMs) { }
}
