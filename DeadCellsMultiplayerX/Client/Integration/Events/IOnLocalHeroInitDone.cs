namespace DeadCellsMultiplayerX.Client.Integration.Events;

using dc.en;
using ModCore.Events;

/// <summary>
/// 客户端本地hero初始化事件
/// </summary>
[Event]
public interface IOnLocalHeroInitDone
{
    public void OnHeroInitDone(Hero hero);
}
