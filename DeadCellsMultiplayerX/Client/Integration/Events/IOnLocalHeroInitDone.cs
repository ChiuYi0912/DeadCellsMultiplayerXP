namespace DeadCellsMultiplayerX.Client.Integration.Events;

using dc.en;
using DeadCellsMultiplayerX.Client.Integration.Hooks;
using ModCore.Events;

/// <summary>
/// 客户端本地hero初始化事件
/// </summary>
/// <remarks>
/// 由 <see cref="GuestGameHookAdapter.Hook_Game_init"/> 注册的原生 heroInitDone 信号触发。
/// </remarks>
[Event]
public interface IOnLocalHeroInitDone
{
    public void OnHeroInitDone(Hero hero);
}
