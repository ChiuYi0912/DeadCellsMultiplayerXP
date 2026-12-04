namespace DeadCellsMultiplayerX.Server.Session.Connection;

using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Contracts.Lobby;
using DeadCellsMultiplayerX.Contracts.Protocol;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Networking.Rpc.Contracts;

/// <summary>Exposes client requests without exposing the connection's lifecycle methods.</summary>
internal sealed class ServerGuestRpc(ServerGuestConnection connection) : IServerRPC
{
    public Task<HelloResponse> Hello(HelloRequest request)
        => Task.FromResult(connection.ValidateProtocol(request));

    public Task<bool> CheckVersion(string version)
        => Task.FromResult(connection.ValidateVersion(version));

    public Task SetGuestInfo(GuestInfo info)
    {
        connection.UpdateGuestInfo(info);
        return Task.CompletedTask;
    }

    public Task UploadSavedata(byte[] data)
        => connection.LoadInitialSaveAsync(data);

    public Task<byte[]> DownloadSavedata()
        => connection.ReadSaveAsync();

    public Task<byte[]> RequestAreaInfo(IServerRPC.AreaInfoRequest request)
        => Task.FromResult(connection.CollectAreaInfo(request));

    public Task<long> GetTimeStamp()
        => Task.FromResult(connection.Session.CurrentTimeStamp);

    public Task SubmitLevelVote(LevelVote vote)
        => connection.SubmitLevelVoteAsync(vote);

    public Task Ping() => Task.CompletedTask;

    public Task UploadClientWorldFrame(ClientWorldFrame frame)
    {
        connection.AcceptClientFrame(frame);
        return Task.CompletedTask;
    }

    public Task<WorldFrameBundle> RequestWorldFrames(WorldFrameRangeRequest request)
        => connection.ReadWorldFramesAsync(request);

    public Task<bool> SubmitHeroCommands(HeroCommandMessage[] commands)
        => connection.SubmitHeroCommandsAsync(commands);

    public Task<WorldResync> RequestWorldResync(int knownEpoch)
        => connection.BuildWorldResyncAsync(knownEpoch);
}
