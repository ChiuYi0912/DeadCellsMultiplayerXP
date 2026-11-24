namespace DeadCellsMultiplayerX.Networking.HeroMessages;

/// <summary>由 World 使用的交付时机；接收器本身不调度时间线。</summary>
internal enum HeroMessageDelivery : byte
{
    Immediate = 1,
    PresentationTimeline = 2,
}
