namespace DeadCellsMultiplayerX.Server.Session.Rpc;

using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Contracts.Lobby;
using DeadCellsMultiplayerX.Contracts.Protocol;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Foundation.Versioning;
using DeadCellsMultiplayerX.Gameplay.Serialization;
using DeadCellsMultiplayerX.Networking.HeroMessages;
using DeadCellsMultiplayerX.Networking.Rpc.Contracts;
using DeadCellsMultiplayerX.Server.Session.World;
using DeadCellsMultiplayerX.Server.Session.World.Areas;

internal sealed class ServerGuestRpc(ServerGuestConnection connection) : IServerRPC
{
    private bool protocolAccepted;
    private bool versionAccepted;

    public Task<long> GetTimeStamp() => Task.FromResult(connection.Session.Clock.Now);
    public Task Ping() => Task.CompletedTask;

    public Task<HelloResponse> Hello(HelloRequest request)
    {
        var hello = this.ValidateProtocol(request);
        this.protocolAccepted = hello.Accepted;
        return Task.FromResult(hello);
    }

    public Task<bool> CheckVersion(string version)
    {
        this.versionAccepted = this.ValidateVersion(version);
        return Task.FromResult(this.versionAccepted);
    }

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
            Epoch = connection.Session.Game.Levels.Epoch,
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
        ArgumentNullException.ThrowIfNull(info);
        var invalidRegistration = !this.protocolAccepted || !this.versionAccepted;
        if (invalidRegistration)
        {
            throw new InvalidOperationException("Complete protocol and version checks before registration.");
        }

        if (!string.Equals(info.Guid, connection.ConnectionGuid, StringComparison.Ordinal))
        {
            connection.Logger.Warning(
                "Guest info GUID mismatch: connection={Connection} reported={Reported}; " +
                "keeping connection GUID",
                connection.ConnectionGuid, info.Guid);
            info.Guid = connection.ConnectionGuid;
        }

        connection.Register(info);
        return Task.CompletedTask;
    }

    public Task UploadSavedata(byte[] data)
    {
        this.RequireGuest();
        if (!connection.IsOwner)
        {
            throw new UnauthorizedAccessException("Only the registered lobby owner can upload a save.");
        }
        var emptySave = data is not { Length: > 0 };
        if (emptySave)
        {
            throw new InvalidDataException("Missing owner save.");
        }
        return connection.Session.Game.Loader.LoadOnceAsync(data).WaitAsync(connection.DisposeToken);
    }

    private void RequireGuest()
    {
        connection.Session.VerifyGameThread();
        ObjectDisposedException.ThrowIf(connection.IsDisposed || connection.Session.IsDisposed, connection);
        if (!connection.Registered)
        {
            throw new InvalidOperationException("Guest registration required.");
        }
    }

    public Task<byte[]> DownloadSavedata()
    {
        this.RequireGuest();
        return connection.Session.Game.Loader.ReadSavedGameAsync(connection.DisposeToken);
    }

    public Task<byte[]> RequestAreaInfo(IServerRPC.AreaInfoRequest request)
    {
        this.RequireGuest();
        ArgumentNullException.ThrowIfNull(request);
        var areaInfo = LevelCollisions.Read(request.SubLevelId, request.Rect);
        return Task.FromResult(GameDataSerializer.Serialize(areaInfo));
    }

    public Task SubmitLevelVote(LevelVote info)
    {
        this.RequireGuest();
        return connection.Session.Game.Levels.Transition
            .SubmitLevelVoteAsync(connection.ConnectionGuid, info);
    }

    public Task UploadClientWorldFrame(ClientWorldFrame frame)
    {
        connection.Session.VerifyGameThread();
        var inactiveGuest = !connection.Registered || connection.IsDisposed || connection.Session.IsDisposed;
        if (inactiveGuest)
        {
            return Task.CompletedTask;
        }
        connection.Session.World?.ReceiveClientFrame(connection.ConnectionGuid, frame);
        return Task.CompletedTask;
    }

    public Task<bool> SubmitHeroCommands(HeroCommandMessage[] commands)
    {
        connection.Session.VerifyGameThread();
        var world = connection.Session.World;
        return !connection.Registered || connection.IsDisposed || connection.Session.IsDisposed || world == null || !world.IsRunning
            ? Task.FromResult(false)
            : world.Heroes.Commands.Enqueue(connection.ConnectionGuid, commands);
    }

    public Task<WorldFrameBundle> RequestWorldFrames(WorldFrameRangeRequest request)
        => this.ReadWorldAsync(world => world.Frames.GetFrames(request, connection.Session.Clock.Now));

    public Task<WorldResync> RequestWorldResync(int knownEpoch)
        => this.ReadWorldAsync(world => world.Frames.BuildResync(connection.Session.Clock.Now));

    private Task<T> ReadWorldAsync<T>(Func<ServerWorld, T> read)
    {
        this.RequireGuest();
        return connection.Session.Game.Levels.ReadWorldAsync(read, connection.DisposeToken);
    }
}
