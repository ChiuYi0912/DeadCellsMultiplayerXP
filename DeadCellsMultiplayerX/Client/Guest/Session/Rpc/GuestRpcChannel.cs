namespace DeadCellsMultiplayerX.Client.Guest.Session.Rpc;

using System.Diagnostics;
using DeadCellsMultiplayerX.Networking.Rpc.Contracts;
using DeadCellsMultiplayerX.Networking.Transport;
using Microsoft.VisualStudio.Threading;
using Nerdbank.Streams;
using Serilog;
using StreamJsonRpc;

/// <summary>Owns one RPC endpoint, its multiplexed transport and its trace listeners.</summary>
internal sealed class GuestRpcChannel : IDisposable, System.IAsyncDisposable
{
    private readonly Stream stream;
    private readonly string role;
    private readonly SynchronizationContext gameContext;
    private readonly CancellationToken stopToken;
    private readonly JsonRpc rpc;
    private readonly MultiplexingStream multiplexingStream;
    private readonly TraceSource traceSource;
    private readonly ILogger logger = Log.ForContext<GuestRpcChannel>();
    private Task? shutdown;

    public GuestRpcChannel(Stream stream, string role,
        SynchronizationContext gameContext,
        CancellationToken stopToken
    )
    {
        this.stream = stream;
        this.role = role;
        this.gameContext = gameContext;
        this.stopToken = stopToken;
        this.rpc = stream.CreateJsonRpc(role, out this.multiplexingStream, out this.traceSource);
    }

    public event Action? Disconnected;

    public bool IsOpen => !this.rpc.IsDisposed;

    public TPeer Attach<TPeer>() where TPeer : class => this.rpc.Attach<TPeer>();

    public void Start(IGuestRPC? target = null)
    {
        if (target != null)
        {
            this.rpc.SynchronizationContext = this.gameContext;
            this.rpc.AddLocalRpcTarget(typeof(IGuestRPC), target,
                new JsonRpcTargetOptions { DisposeOnDisconnect = false });
        }

        this.rpc.Disconnected += this.OnDisconnected;
        this.rpc.StartListening();
    }

    private void OnDisconnected(object? sender, JsonRpcDisconnectedEventArgs e)
    {
        var closingLocally = e.Reason == DisconnectedReason.LocallyDisposed || this.stopToken.IsCancellationRequested;
        if (closingLocally)
        {
            return;
        }

        this.logger.Warning(e.Exception, "{Role} RPC disconnected: {Reason}: {Description}",
            this.role, e.Reason, e.Description);
        this.Disconnected?.Invoke();
    }

    public void Dispose() => _ = this.DisposeAsync().AsTask();

    public async ValueTask DisposeAsync()
    {
        await this.gameContext;
        await (this.shutdown ??= CloseAsync()).ConfigureAwait(false);

        async Task CloseAsync()
        {
            this.rpc.Disconnected -= this.OnDisconnected;
            this.Disconnected = null;
            var muxClose = this.multiplexingStream.DisposeAsync().AsTask();
            this.rpc.Dispose();
            this.stream.Dispose();

            var pending = Task.WhenAll(muxClose, this.multiplexingStream.Completion, this.rpc.DispatchCompletion);
            await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            this.traceSource.Close();

            if (pending.Exception is { } error)
            {
                this.logger.Debug(error, "{Role} RPC shutdown completed with errors", this.role);
            }
        }
    }
}
