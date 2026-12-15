namespace DeadCellsMultiplayerX.Server.Session;

using System.IO.Pipes;
using DeadCellsMultiplayerX.Networking.Transport;
using Microsoft.VisualStudio.Threading;
using Nerdbank.Streams;
using Serilog;

/// <summary>Owns the Host pipes, outer mux and channels until a guest connection accepts ownership.</summary>
internal sealed class ServerTransport(ILogger logger) : System.IAsyncDisposable
{
    private readonly Lock gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly ILogger logger = logger;
    private AnonymousPipeClientStream? outPipe;
    private AnonymousPipeClientStream? inPipe;
    private MultiplexingStream? mux;
    private MultiplexingStream.Channel? mainChannel;
    private Stream? mainReader;
    private Stream? pendingGuestStream;
    private bool acceptingStopped;

    internal async Task RunAsync(ServerGuests guests)
    {
        await Task.Yield().ConfigureAwait(false);
        var token = this.lifetime.Token;
        token.ThrowIfCancellationRequested();
        this.outPipe = new(PipeDirection.Out, Environment.GetEnvironmentVariable("DCMP_HOST_IN_PIPE")!);
        this.inPipe = new(PipeDirection.In, Environment.GetEnvironmentVariable("DCMP_HOST_OUT_PIPE")!);
        token.ThrowIfCancellationRequested();
        this.outPipe.WriteByte(0x32);

        this.logger.Information("Waiting host...");
        this.mux = await MultiplexingStream.CreateAsync(
            FullDuplexStream.Splice(this.inPipe, this.outPipe),
            new MultiplexingStream.Options { ProtocolMajorVersion = 3 }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        await Task.Delay(10, token).ConfigureAwait(false);

        this.logger.Information("Binding main channel...");
        this.mainChannel = await this.mux.AcceptChannelAsync("main", token).ConfigureAwait(false);
        this.mainReader = this.mainChannel.AsStream();
        this.logger.Information("Waiting guests...");

        var number = new byte[4];
        var role = new byte[1];
        var admissionClosed = false;
        while (true)
        {
            await this.mainReader.ReadAtLeastAsync(number, 4, true, token).ConfigureAwait(false);
            var channelId = BitConverter.ToInt32(number);
            if (channelId == -2)
            {
                return;
            }
            if (admissionClosed)
            {
                throw new InvalidDataException("Cannot add a guest after the game starts.");
            }
            if (channelId == -1)
            {
                admissionClosed = true;
                continue;
            }

            // The Host supplies the role on its private control channel.
            await this.mainReader.ReadExactlyAsync(role, token).ConfigureAwait(false);
            this.logger.Information("Connecting from channel {Id}", channelId);
            var channel = this.mux.AcceptChannel(channelId);
            var stream = channel.AsStream();
            var transferred = false;
            try
            {
                lock (this.gate)
                {
                    token.ThrowIfCancellationRequested();
                    this.pendingGuestStream = stream;
                }
                var guid = await StreamUtils.ReadGuestGuidAsync(stream, token).ConfigureAwait(false);
                lock (this.gate)
                {
                    token.ThrowIfCancellationRequested();
                    // During registration only this operation owns the handoff. Session
                    // rejects it if stopping; StopAccepting must not close an accepted stream.
                    this.pendingGuestStream = null;
                }
                transferred = await guests.AcceptAsync(channel, stream, guid, role[0] == 1).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                this.logger.Warning(ex, "Failed to accept guest channel {Id}", channelId);
            }
            finally
            {
                lock (this.gate)
                {
                    if (ReferenceEquals(this.pendingGuestStream, stream))
                    {
                        this.pendingGuestStream = null;
                    }
                }
                if (!transferred)
                {
                    stream.Dispose();
                    channel.Dispose();
                }
            }
        }
    }

    /// <summary>Interrupts only admission; accepted guest channels remain alive until their owners stop.</summary>
    public void StopAccepting()
    {
        Stream? pending;
        Stream? reader;
        lock (this.gate)
        {
            if (this.acceptingStopped)
            {
                return;
            }
            this.acceptingStopped = true;
            pending = this.pendingGuestStream;
            reader = this.mainReader;
        }
        this.lifetime.Cancel();
        pending?.Dispose();
        reader?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        this.mainReader?.Dispose();
        this.mainChannel?.Dispose();
        if (this.mux != null)
        {
            var closed = Task.WhenAll(this.mux.DisposeAsync().AsTask(), this.mux.Completion);
            await closed.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (closed.Exception != null)
            {
                this.logger.Debug(closed.Exception, "Host channel closed with errors");
            }
        }
        this.inPipe?.Dispose();
        this.outPipe?.Dispose();
        this.lifetime.Dispose();
    }
}
