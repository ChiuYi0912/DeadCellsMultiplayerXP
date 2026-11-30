namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

using dc.cine;
using dc.pr;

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
