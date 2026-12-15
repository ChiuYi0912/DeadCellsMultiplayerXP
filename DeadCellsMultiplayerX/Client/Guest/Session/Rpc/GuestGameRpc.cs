namespace DeadCellsMultiplayerX.Client.Guest.Session.Rpc;

using DeadCellsMultiplayerX.Client.Guest.Session.Native;
using DeadCellsMultiplayerX.Client.Guest.Session.Upload;
using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Contracts.Lobby;
using DeadCellsMultiplayerX.Contracts.Protocol;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Foundation.Versioning;
using DeadCellsMultiplayerX.Networking.HeroMessages;
using DeadCellsMultiplayerX.Networking.Rpc.Contracts;
using Nerdbank.MessagePack;
using PolyType.SourceGenerator;
using PolyType;

internal sealed class GuestGameRpc(GuestGameLifetime game, GuestFrameUploader uploader, CancellationToken stopToken)
    : IGuestRPC
{
    internal bool Registered { get; private set; }
    internal int LastWorldFrameBytes { get; private set; }

#if DEBUG
    private static readonly MessagePackSerializer FrameSizeSerializer = new();
#endif

    internal async Task RegisterGuest(IServerRPC server, GuestInfo guest)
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
        stopToken.ThrowIfCancellationRequested();

        if (hello is not { Accepted: true })
        {
            throw new InvalidDataException($"Guest handshake rejected: {hello?.Reason ?? "missing reply"}");
        }

        var hasIncompatibleProtocol = hello.ServerMajor != ProtocolVersion.Major
            || (hello.Capabilities & ProtocolVersion.RequiredCapabilities) != ProtocolVersion.RequiredCapabilities
            || hello.HeroMessageFingerprint != HeroMessageProtocol.Catalog.Fingerprint;
        if (hasIncompatibleProtocol)
        {
            throw new InvalidDataException("Server hero message protocol does not match the client.");
        }

        var isVersionMismatch = !await server.CheckVersion(modVersion);
        if (isVersionMismatch)
        {
            throw new InvalidDataException("Guest game version mismatch.");
        }

        stopToken.ThrowIfCancellationRequested();
        await server.SetGuestInfo(guest);
        this.Registered = true;
    }

    public Task EnterNewLevel(byte[] saveData)
        => game.Loader.LoadOnceAsync(saveData);

    public Task EnterNextLevel(LevelTransitionCommand command)
    {
        game.Levels.EnterServerLevel(command);
        return Task.CompletedTask;
    }

    public Task SyncWorldFrame(WorldFrame frame)
    {
        var inactive = !this.Registered || stopToken.IsCancellationRequested;
        if (inactive || frame is null)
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

        game.Levels.ReceiveWorldFrame(frame);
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
