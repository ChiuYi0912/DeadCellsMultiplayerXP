namespace DeadCellsMultiplayerX.Client.Session.Guest;

using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Networking.Rpc.Contracts;

/// <summary>Exposes server callbacks without exposing the session's lifecycle methods.</summary>
internal sealed class GuestGameRpc(GuestGameSession session) : IGuestRPC
{
    public Task EnterNewLevel(byte[] saveData)
        => session.LoadInitialSaveOnceAsync(saveData);

    public Task EnterNextLevel(LevelTransitionCommand command)
    {
        session.ApplyServerLevelTransition(command);
        return Task.CompletedTask;
    }

    public Task SyncWorldFrame(WorldFrame frame)
    {
        session.ReceiveServerWorldFrame(frame);
        return Task.CompletedTask;
    }

    public Task<ClientFrameBundle> RequestClientFrames(ClientFrameRangeRequest request)
        => Task.FromResult(session.BuildClientFrameBundle(request));
}
