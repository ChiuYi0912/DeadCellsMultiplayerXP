namespace DeadCellsMultiplayerX.Networking.Rpc;

using System.Diagnostics;
using DeadCellsMultiplayerX.Networking.Transport;
using Microsoft.VisualStudio.Threading;
using Nerdbank.Streams;
using Serilog;
using StreamJsonRpc;

internal sealed class GameRpcChannel : IDisposable, System.IAsyncDisposable
{
    private readonly Stream stream;
    private readonly MultiplexingStream.Channel? outerChannel;
    private readonly string role;
    private readonly SynchronizationContext gameContext;
    private readonly CancellationToken stopToken;
    private readonly JsonRpc rpc;
    private readonly MultiplexingStream multiplexingStream;
    private readonly TraceSource traceSource;
    private readonly ILogger logger = Log.ForContext<GameRpcChannel>();
    private Task? shutdown;

    public GameRpcChannel(Stream stream, string role,
        SynchronizationContext gameContext,
        CancellationToken stopToken, MultiplexingStream.Channel? outerChannel = null
    )
    {
        this.stream = stream;
        this.outerChannel = outerChannel;
        this.role = role;
        this.gameContext = gameContext;
        this.stopToken = stopToken;
        this.rpc = stream.CreateJsonRpc(role, out this.multiplexingStream, out this.traceSource);
    }

    public event Action? Disconnected;

    public bool IsOpen => !this.rpc.IsDisposed;

    public TPeer Attach<TPeer>() where TPeer : class => this.rpc.Attach<TPeer>();

    public void Start<TContract>(TContract target) where TContract : class
        => this.Start(target, typeof(TContract));

    public void Start() => this.Start(null, null);

    private void Start(object? target, Type? contract)
    {
        if (target != null)
        {
            this.rpc.SynchronizationContext = this.gameContext;
            this.rpc.AddLocalRpcTarget(contract!, target,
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

        var peerClosed = e.Reason == DisconnectedReason.RemotePartyTerminated && e.Exception == null;
        if (peerClosed)
        {
            this.logger.Information("{Role} RPC stream closed by peer", this.role);
        }
        else
        {
            this.logger.Warning(e.Exception, "{Role} RPC disconnected: {Reason}: {Description}",
                this.role, e.Reason, e.Description);
        }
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
            this.outerChannel?.Dispose();

            var pending = Task.WhenAll(muxClose, this.multiplexingStream.Completion, this.rpc.DispatchCompletion);
            await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            this.traceSource.Close();

            if (pending.Exception != null)
            {
                this.logger.Debug(pending.Exception, "{Role} RPC shutdown completed with errors", this.role);
            }
        }
    }
}
