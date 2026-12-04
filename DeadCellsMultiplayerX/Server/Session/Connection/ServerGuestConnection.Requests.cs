namespace DeadCellsMultiplayerX.Server.Session.Connection;

using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Contracts.Lobby;
using DeadCellsMultiplayerX.Contracts.Protocol;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Levels;
using DeadCellsMultiplayerX.Engine.Serialization;
using DeadCellsMultiplayerX.Foundation.Versioning;
using DeadCellsMultiplayerX.Networking.HeroMessages;
using DeadCellsMultiplayerX.Networking.Rpc.Contracts;
using Microsoft.VisualStudio.Threading;

internal sealed partial class ServerGuestConnection
{
    /// <summary>
    /// 协议握手；版本不匹配时在进入游戏逻辑前拒绝连接。
    /// </summary>
    internal HelloResponse ValidateProtocol(HelloRequest request)
    {
        this.Session.VerifyGameThread();
        ObjectDisposedException.ThrowIf(this.IsDisposed || this.Session.IsDisposed, this);
        var response = new HelloResponse
        {
            ServerMajor = ProtocolVersion.Major,
            ServerMinor = ProtocolVersion.Minor,
            Capabilities = ProtocolVersion.SupportedCapabilities,
            HeroMessageFingerprint = HeroMessageProtocol.Catalog.Fingerprint,
            Epoch = this.worlds.Epoch,
        };

        if (request == null)
        {
            response.Reason = "missing hello request";
            return response;
        }

        if (request.MAJOR != ProtocolVersion.Major)
        {
            response.Reason =
                $"protocol major mismatch: client={request.MAJOR} " +
                $"server={ProtocolVersion.Major}";
            this.Logger.Warning(
                "Protocol rejected: guid={Guid} {Reason}",
                this.ConnectionGuid, response.Reason);
            return response;
        }

        if (request.MINOR > ProtocolVersion.Minor)
        {
            response.Reason =
                $"protocol minor too new: client={request.MINOR} " +
                $"server={ProtocolVersion.Minor}";
            this.Logger.Warning(
                "Protocol rejected: guid={Guid} {Reason}",
                this.ConnectionGuid, response.Reason);
            return response;
        }

        if ((request.Capabilities & ProtocolVersion.RequiredCapabilities)
            != ProtocolVersion.RequiredCapabilities)
        {
            response.Reason =
                $"missing capabilities: client=0x{request.Capabilities:X} " +
                $"required=0x{ProtocolVersion.RequiredCapabilities:X}";
            this.Logger.Warning(
                "Protocol rejected: guid={Guid} {Reason}",
                this.ConnectionGuid, response.Reason);
            return response;
        }

        if (request.HeroMessageFingerprint != HeroMessageProtocol.Catalog.Fingerprint)
        {
            response.Reason = "hero message catalog fingerprint mismatch";
            return response;
        }
        response.Accepted = true;

        this.Logger.Information(
            "Protocol accepted: guid={Guid} mod={ModVersion} " +
            "client={ClientMajor}.{ClientMinor} server={ServerMajor}.{ServerMinor} " +
            "caps=0x{Capabilities:X}",
            this.ConnectionGuid, request.ModVersion,
            request.MAJOR, request.MINOR,
            ProtocolVersion.Major, ProtocolVersion.Minor,
            request.Capabilities);

        return response;
    }

    internal bool ValidateVersion(string version)
    {
        this.Session.VerifyGameThread();
        ObjectDisposedException.ThrowIf(this.IsDisposed || this.Session.IsDisposed, this);
        if (Version.Parse(version) != VersionUtils.ModVersion)
        {
            this.Logger.Error(
                "Dismatch version: guid={Guid} ver={Ver}",
                this.ConnectionGuid, version);
            this.versionDisconnectTask ??= this.DisconnectAfterVersionMismatchAsync();
            return false;
        }
        return true;
    }

    private async Task DisconnectAfterVersionMismatchAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), this.DisposeToken).ConfigureAwait(false);
            await this.Session.GameContext;
            if (!this.IsDisposed && !this.Session.IsDisposed && this.rpc?.IsDisposed == false)
            {
                this.Dispose();
            }
        }
        catch (OperationCanceledException) when (this.IsDisposed)
        {
        }
        catch (Exception ex)
        {
            this.Logger.Warning(ex, "Version mismatch disconnect failed");
        }
    }

    internal void UpdateGuestInfo(GuestInfo info)
    {
        this.Session.VerifyGameThread();
        ObjectDisposedException.ThrowIf(this.IsDisposed || this.Session.IsDisposed, this);
        if (info == null)
        {
            return;
        }

        // 连接身份来自握手，不能被后续客户端消息改写；
        // 否则帧/动作会归属到另一个 ServerHero。
        if (!string.Equals(info.Guid, this.ConnectionGuid, StringComparison.Ordinal))
        {
            this.Logger.Warning(
                "Guest info GUID mismatch: connection={Connection} reported={Reported}; " +
                "keeping connection GUID",
                this.ConnectionGuid, info.Guid);
            info.Guid = this.ConnectionGuid;
        }

        this.GuestInfo = info;
    }

    internal Task LoadInitialSaveAsync(byte[] data)
    {
        this.Session.VerifyGameThread();
        ObjectDisposedException.ThrowIf(this.IsDisposed || this.Session.IsDisposed, this);
        return this.worlds.LoadInitialGameAsync(data).WaitAsync(this.DisposeToken);
    }

    internal Task<byte[]> ReadSaveAsync()
    {
        ObjectDisposedException.ThrowIf(this.IsDisposed || this.Session.IsDisposed, this);
        return this.worlds.ReadSavedGameAsync(this.DisposeToken);
    }

    internal byte[] CollectAreaInfo(IServerRPC.AreaInfoRequest request)
    {
        this.Session.VerifyGameThread();
        ObjectDisposedException.ThrowIf(this.IsDisposed || this.Session.IsDisposed, this);
        var areaInfo = NativeLevelSnapshot.CollectArea(request.Rect, request.SubLevelId);
        return GameDataSerializer.Serialize(areaInfo);
    }

    internal Task SubmitLevelVoteAsync(LevelVote info)
        => this.Session.LevelTransitions
            .SubmitLevelVoteAsync(this.ConnectionGuid, info);

    internal void AcceptClientFrame(ClientWorldFrame frame)
    {
        this.Session.VerifyGameThread();
        if (this.IsDisposed || this.Session.IsDisposed)
        {
            return;
        }
        this.worlds.CurrentWorld?.ReceiveClientFrame(this.ConnectionGuid, frame);
    }

    internal Task<bool> SubmitHeroCommandsAsync(HeroCommandMessage[] commands)
    {
        this.Session.VerifyGameThread();
        var world = this.worlds.CurrentWorld;
        return this.IsDisposed || this.Session.IsDisposed || world == null || !world.IsRunning
            ? Task.FromResult(false)
            : world.Actors.QueueHeroCommands(this.ConnectionGuid, commands);
    }

    internal async Task<WorldFrameBundle> ReadWorldFramesAsync(WorldFrameRangeRequest request)
    {
        this.Session.VerifyGameThread();
        ObjectDisposedException.ThrowIf(this.IsDisposed || this.Session.IsDisposed, this);
        while (true)
        {
            var world = await this.worlds.WaitForWorldAsync(this.DisposeToken);
            await this.Session.GameContext;
            this.DisposeToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(world, this.worlds.CurrentWorld) || !world.IsRunning)
            {
                continue;
            }

            return world.Frames.GetFrames(request, this.Session.CurrentTimeStamp);
        }
    }

    internal async Task<WorldResync> BuildWorldResyncAsync(int _)
    {
        this.Session.VerifyGameThread();
        ObjectDisposedException.ThrowIf(this.IsDisposed || this.Session.IsDisposed, this);
        while (true)
        {
            var world = await this.worlds.WaitForWorldAsync(this.DisposeToken);
            await this.Session.GameContext;
            this.DisposeToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(world, this.worlds.CurrentWorld) || !world.IsRunning)
            {
                continue;
            }

            return world.Frames.BuildResync(this.Session.CurrentTimeStamp);
        }
    }
}
