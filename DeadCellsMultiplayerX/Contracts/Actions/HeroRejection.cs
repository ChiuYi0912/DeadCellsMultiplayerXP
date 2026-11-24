namespace DeadCellsMultiplayerX.Contracts.Actions;

/// <summary>
/// 动作被拒绝的稳定原因。
/// </summary>
public enum HeroRejection
{
    None = 0,
    InvalidRequest = 1,
    // 2、4、5 为已移除拒绝原因的保留编号，不重新分配。
    InvalidSlot = 3,
    GameUnavailable = 6,
    NoClientState = 7,
    HeroDead = 8,
    LevelMismatch = 9,
    LevelUnavailable = 10,
    GhostUnavailable = 11,
    UnsupportedKind = 12,
    LoadoutUnavailable = 13,
    NotReady = 14,
    ExecutionFailed = 15,
    ExecutionException = 16,
    ResourceAuthorityUnavailable = 17,
}
