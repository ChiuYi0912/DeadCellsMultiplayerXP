namespace DeadCellsMultiplayerX.Client.Integration.Events;


using dc.en;
using ModCore.Events;

/// <summary>
/// 用于收集本地客户端快照信息
/// </summary>
/// <remarks>在原生 Hero.postUpdate 执行后触发。</remarks>
[Event]
public interface IOnLocalHeroPostUpdate
{
    public void OnPostUpdate(Hero hero);
}
