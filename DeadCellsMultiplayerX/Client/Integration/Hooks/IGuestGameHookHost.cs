namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

using dc.cine;
using dc.pr;

/// <summary>该组 Hook 使用的宿主状态与操作。</summary>
internal interface IGuestGameHookHost
{
    bool IsStopping { get; }
    bool IsInitialLoading { get; }
    string? AuthorizedLevelId { get; }
    Task SubmitLevelVote(string levelId);
    (long Generation, Game Game)? TryBeginLevelTransition(LevelTransition transition, string levelId);
    void OnLevelConstructed(long generation, LevelTransition transition, Game game, string levelId);
    void Quit();
}
