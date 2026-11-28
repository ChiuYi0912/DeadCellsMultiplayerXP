namespace DeadCellsMultiplayerX.Client.Session.Guest;

using System.Diagnostics;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Networking.Transport;
using Nerdbank.Streams;
using Serilog;
using Serilog.Events;
using StreamJsonRpc;

/// <summary>Owns one RPC endpoint, its multiplexed transport and its trace listeners.</summary>
internal sealed class GuestRpcChannel : IDisposable, IAsyncDisposable
{
    private readonly Lock gate = new();
    private readonly Stream stream;
    private readonly MultiplexingStream multiplexingStream;
    private readonly TraceSource traceSource;
    private readonly ILogger logger;
    private TaskCompletionSource? stopped;

    public GuestRpcChannel(Stream stream, string role, ILogger logger)
    {
        this.stream = stream;
        this.logger = logger;
        this.Rpc = stream.CreateJsonRpc(role,
            NetLogSession.CreateJsonRpcFailureListener(role),
            out this.multiplexingStream, out this.traceSource);
    }

    public JsonRpc Rpc { get; }

    public void Dispose() => _ = this.StopAsync();

    public ValueTask DisposeAsync() => new(this.StopAsync());

    private Task StopAsync()
    {
        TaskCompletionSource completion;
        lock (this.gate)
        {
            if (this.stopped != null)
            {
                return this.stopped.Task;
            }
            completion = this.stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        _ = this.FinishStopAsync().ContinueWith(
            task =>
            {
                completion.TrySetResult();
                if (task.IsFaulted)
                {
                    this.logger.Warning(task.Exception, "Guest RPC shutdown failed");
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        return completion.Task;
    }

    private async Task FinishStopAsync()
    {
        var muxStop = this.StopMuxAsync();
        try
        {
            await this.CloseAsync(this.Rpc.Dispose, "close").ConfigureAwait(false);
            await this.CloseAsync(this.stream.Dispose, "input close").ConfigureAwait(false);
            await this.ObserveShutdownAsync(muxStop, "mux close").ConfigureAwait(false);
            await this.ObserveShutdownAsync(this.multiplexingStream.Completion,
                "transport shutdown", LogEventLevel.Debug).ConfigureAwait(false);
            await this.ObserveShutdownAsync(this.Rpc.DispatchCompletion,
                "dispatch shutdown").ConfigureAwait(false);
        }
        finally
        {
            await this.CloseAsync(this.traceSource.Close, "trace close").ConfigureAwait(false);
        }
    }

    // An async boundary also captures a synchronous failure from DisposeAsync.
    private async Task StopMuxAsync()
        => await this.multiplexingStream.DisposeAsync().ConfigureAwait(false);

    private Task CloseAsync(Action close, string operation)
        => this.ObserveShutdownAsync(Task.CompletedTask.ContinueWith(
            _ => close(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default), operation);

    private Task ObserveShutdownAsync(
        Task task, string operation, LogEventLevel level = LogEventLevel.Warning)
        => task.ContinueWith(
            completed =>
            {
                if (completed.IsFaulted)
                {
                    this.logger.Write(level, completed.Exception,
                        "Guest RPC {Operation} failed", operation);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
