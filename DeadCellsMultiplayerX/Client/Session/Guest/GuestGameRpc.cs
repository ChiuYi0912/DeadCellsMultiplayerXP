namespace DeadCellsMultiplayerX.Client.Session.Guest;

using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Contracts.Lobby;
using DeadCellsMultiplayerX.Contracts.Protocol;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Foundation.Versioning;
using DeadCellsMultiplayerX.Networking.HeroMessages;
using DeadCellsMultiplayerX.Networking.Rpc.Contracts;
using Nerdbank.MessagePack;
using PolyType;
using PolyType.SourceGenerator;
using Serilog;

internal sealed class GuestGameRpc(IGuestGameSessionHost host, GuestGameSession session, GuestFrameUploader uploader)
    : IGuestRPC
{
    private readonly IGuestGameSessionHost sessionhost = host;
    private static readonly ILogger logger = Log.ForContext<GuestGameRpc>();

    internal int LastWorldFrameBytes { get; private set; }

#if DEBUG
    private static readonly MessagePackSerializer FrameSizeSerializer = new();
#endif

    internal async Task RegisterGuest(IServerRPC server, GuestInfo guest, CancellationToken token)
    {
        var modVersion = VersionUtils.ModVersion.ToString();
        var hello = await server.Hello(new HelloRequest
        {
            MAJOR = ProtocolVersion.Major,
            MINOR = ProtocolVersion.Minor,
            ModVersion = modVersion,
            Capabilities = ProtocolVersion.SupportedCapabilities,
            HeroMessageFingerprint = HeroMessageProtocol.Catalog.Fingerprint,
        });
        token.ThrowIfCancellationRequested();

        if (hello is not { Accepted: true })
        {
            const string Reason = $"Guest handshake rejected: missing reply";
            this.sessionhost.RequestStop(true);
            logger.Error(Reason);
        }

        var hasIncompatibleProtocol = hello.ServerMajor != ProtocolVersion.Major
            || (hello.Capabilities & ProtocolVersion.RequiredCapabilities) != ProtocolVersion.RequiredCapabilities
            || hello.HeroMessageFingerprint != HeroMessageProtocol.Catalog.Fingerprint;
        if (hasIncompatibleProtocol)
        {
            const string Reason = "Server hero message protocol does not match the client.";
            this.sessionhost.RequestStop(true);
            logger.Error(Reason);
        }

        var isVersionMismatch = !await server.CheckVersion(modVersion);
        if (isVersionMismatch)
        {
            const string Reason = "Guest game version mismatch.";
            this.sessionhost.RequestStop(true);
            logger.Error(Reason);
        }

        token.ThrowIfCancellationRequested();
        await server.SetGuestInfo(guest);
    }

    public Task EnterNewLevel(byte[] saveData)
        => session.LoadInitialSaveOnceAsync(saveData);

    public Task EnterNextLevel(LevelTransitionCommand command)
    {
        session.Levels.EnterServerLevel(command);
        return Task.CompletedTask;
    }

    public Task SyncWorldFrame(WorldFrame frame)
    {
        if (frame == null)
        {
            return Task.CompletedTask;
        }
        if (!session.IsConnected)
        {
            return Task.CompletedTask;
        }

#if DEBUG
        if (WorldFrameDebug.ConsumeDropServerFrame())
        {
            return Task.CompletedTask;
        }

        if (DebugFlags.Get("netstat-Measure"))
        {
            this.MeasureWorldFrame(frame);
        }
#endif

        session.Levels.ObserveServerEpoch(frame.Epoch);
        session.ClientWorld?.ReceiveWorldFrame(frame);
        return Task.CompletedTask;
    }

    public Task<ClientFrameBundle> RequestClientFrames(ClientFrameRangeRequest request)
        => Task.FromResult(uploader.BuildBundle(request));

#if DEBUG

    private void MeasureWorldFrame(WorldFrame frame)
    {
        var shape = TypeShapeProvider_DeadCellsMultiplayerX.Default
            .GetTypeShapeOrThrow<WorldFrame>();

        this.LastWorldFrameBytes = FrameSizeSerializer
            .Serialize(frame, shape)
            .Length;
    }
#endif
}
