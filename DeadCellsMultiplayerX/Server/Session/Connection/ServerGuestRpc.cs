namespace DeadCellsMultiplayerX.Server.Session.Connection;

using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Contracts.Lobby;
using DeadCellsMultiplayerX.Contracts.Protocol;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Foundation.Versioning;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Gameplay.Serialization;
using DeadCellsMultiplayerX.Networking.HeroMessages;
using DeadCellsMultiplayerX.Networking.Rpc.Contracts;
using DeadCellsMultiplayerX.Server.World;
using DeadCellsMultiplayerX.Server.World.Replication.Areas;
using Microsoft.VisualStudio.Threading;

internal sealed class ServerGuestRpc(ServerGuestConnection connection, WorldCoordinator worlds) : IServerRPC
{
    public Task<long> GetTimeStamp() => Task.FromResult(connection.Session.CurrentTimeStamp);
    public Task Ping() => Task.CompletedTask;

    public Task<HelloResponse> Hello(HelloRequest request) => Task.FromResult(this.ValidateProtocol(request));
    public Task<bool> CheckVersion(string version) => Task.FromResult(this.ValidateVersion(version));

    /// <summary>
    /// 协议握手；版本不匹配时在进入游戏逻辑前拒绝连接。
    /// </summary>
    private HelloResponse ValidateProtocol(HelloRequest request)
    {
        connection.Session.VerifyGameThread();
        ObjectDisposedException.ThrowIf(connection.IsDisposed || connection.Session.IsDisposed, connection);
        var response = new HelloResponse
        {
            ServerMajor = ProtocolVersion.Major,
            ServerMinor = ProtocolVersion.Minor,
            Capabilities = ProtocolVersion.SupportedCapabilities,
            HeroMessageFingerprint = HeroMessageProtocol.Catalog.Fingerprint,
            Epoch = worlds.Epoch,
        };

        if (request == null)
        {
            response.Reason = "missing hello request";
            return response;
        }

        var majorDiffersFromMajor = request.MAJOR != ProtocolVersion.Major;
        if (majorDiffersFromMajor)
        {
            response.Reason =
                $"protocol major mismatch: client={request.MAJOR} " +
                $"server={ProtocolVersion.Major}";
            connection.Logger.Warning(
                "Protocol rejected: guid={Guid} {Reason}",
                connection.ConnectionGuid, response.Reason);
            return response;
        }

        var minorExceedsMinor = request.MINOR > ProtocolVersion.Minor;
        if (minorExceedsMinor)
        {
            response.Reason =
                $"protocol minor too new: client={request.MINOR} " +
                $"server={ProtocolVersion.Minor}";
            connection.Logger.Warning(
                "Protocol rejected: guid={Guid} {Reason}",
                connection.ConnectionGuid, response.Reason);
            return response;
        }

        var requestDiffersFromRequiredCapabilities = (request.Capabilities & ProtocolVersion.RequiredCapabilities)
            != ProtocolVersion.RequiredCapabilities;
        if (requestDiffersFromRequiredCapabilities)
        {
            response.Reason =
                $"missing capabilities: client=0x{request.Capabilities:X} " +
                $"required=0x{ProtocolVersion.RequiredCapabilities:X}";
            connection.Logger.Warning(
                "Protocol rejected: guid={Guid} {Reason}",
                connection.ConnectionGuid, response.Reason);
            return response;
        }

        var heroMessageFingerprintDiffersFromFingerprint = request.HeroMessageFingerprint != HeroMessageProtocol.Catalog.Fingerprint;
        if (heroMessageFingerprintDiffersFromFingerprint)
        {
            response.Reason = "hero message catalog fingerprint mismatch";
            return response;
        }
        response.Accepted = true;

        connection.Logger.Information(
            "Protocol accepted: guid={Guid} mod={ModVersion} " +
            "client={ClientMajor}.{ClientMinor} server={ServerMajor}.{ServerMinor} " +
            "caps=0x{Capabilities:X}",
            connection.ConnectionGuid, request.ModVersion,
            request.MAJOR, request.MINOR,
            ProtocolVersion.Major, ProtocolVersion.Minor,
            request.Capabilities);

        return response;
    }

    private bool ValidateVersion(string version)
    {
        connection.Session.VerifyGameThread();
        ObjectDisposedException.ThrowIf(connection.IsDisposed || connection.Session.IsDisposed, connection);
        var isVersionMismatch = !Version.TryParse(version, out var parsed) || parsed != VersionUtils.ModVersion;
        if (isVersionMismatch)
        {
            connection.Logger.Error(
                "Mismatched version: guid={Guid} ver={Ver}",
                connection.ConnectionGuid, version);
            connection.RejectVersion();
            return false;
        }
        return true;
    }

    public Task SetGuestInfo(GuestInfo info)
    {
        connection.Session.VerifyGameThread();
        ObjectDisposedException.ThrowIf(connection.IsDisposed || connection.Session.IsDisposed, connection);
        if (info == null)
        {
            return Task.CompletedTask;
        }

        // 连接身份来自握手，不能被后续客户端消息改写；
        // 否则帧/动作会归属到另一个 ServerHero。
        if (!string.Equals(info.Guid, connection.ConnectionGuid, StringComparison.Ordinal))
        {
            connection.Logger.Warning(
                "Guest info GUID mismatch: connection={Connection} reported={Reported}; " +
                "keeping connection GUID",
                connection.ConnectionGuid, info.Guid);
            info.Guid = connection.ConnectionGuid;
        }

        connection.GuestInfo = info;
        return Task.CompletedTask;
    }

    public Task UploadSavedata(byte[] data)
    {
        connection.Session.VerifyGameThread();
        ObjectDisposedException.ThrowIf(connection.IsDisposed || connection.Session.IsDisposed, connection);
        return worlds.LoadInitialGameAsync(data).WaitAsync(connection.DisposeToken);
    }

    public Task<byte[]> DownloadSavedata()
    {
        ObjectDisposedException.ThrowIf(connection.IsDisposed || connection.Session.IsDisposed, connection);
        return worlds.ReadSavedGameAsync(connection.DisposeToken);
    }

    public Task<byte[]> RequestAreaInfo(IServerRPC.AreaInfoRequest request)
    {
        connection.Session.VerifyGameThread();
        ObjectDisposedException.ThrowIf(connection.IsDisposed || connection.Session.IsDisposed, connection);
        var map = GameLevels.At(dc.pr.Game.Class.ME, request.SubLevelId)?.map
            ?? throw new InvalidDataException("Requested sub-level is not loaded.");
        var areaInfo = LevelCollisions.Read(map, request.Rect);
        return Task.FromResult(GameDataSerializer.Serialize(areaInfo));
    }

    public Task SubmitLevelVote(LevelVote info)
        => connection.Session.LevelTransitions
            .SubmitLevelVoteAsync(connection.ConnectionGuid, info);

    public Task UploadClientWorldFrame(ClientWorldFrame frame)
    {
        connection.Session.VerifyGameThread();
        var connectionIsDisposedOrSessionIsDisposed = connection.IsDisposed || connection.Session.IsDisposed;
        if (connectionIsDisposedOrSessionIsDisposed)
        {
            return Task.CompletedTask;
        }
        worlds.CurrentWorld?.ReceiveClientFrame(connection.ConnectionGuid, frame);
        return Task.CompletedTask;
    }

    public Task<bool> SubmitHeroCommands(HeroCommandMessage[] commands)
    {
        connection.Session.VerifyGameThread();
        var world = worlds.CurrentWorld;
        return connection.IsDisposed || connection.Session.IsDisposed || world == null || !world.IsRunning
            ? Task.FromResult(false)
            : world.Actors.QueueHeroCommands(connection.ConnectionGuid, commands);
    }

    public Task<WorldFrameBundle> RequestWorldFrames(WorldFrameRangeRequest request)
        => this.ReadWorldAsync(world => world.Frames.GetFrames(request, connection.Session.CurrentTimeStamp));

    public Task<WorldResync> RequestWorldResync(int knownEpoch)
        => this.ReadWorldAsync(world => world.Frames.BuildResync(connection.Session.CurrentTimeStamp));

    private async Task<T> ReadWorldAsync<T>(Func<ServerWorld, T> read)
    {
        connection.Session.VerifyGameThread();
        ObjectDisposedException.ThrowIf(connection.IsDisposed || connection.Session.IsDisposed, connection);
        while (true)
        {
            var world = await worlds.WaitForWorldAsync(connection.DisposeToken);
            await connection.Session.GameContext;
            connection.DisposeToken.ThrowIfCancellationRequested();
            var worldMatchesCurrentWorldAndIsRunning = ReferenceEquals(world, worlds.CurrentWorld) && world.IsRunning;
            if (worldMatchesCurrentWorldAndIsRunning)
            {
                return read(world);
            }
        }
    }
}
