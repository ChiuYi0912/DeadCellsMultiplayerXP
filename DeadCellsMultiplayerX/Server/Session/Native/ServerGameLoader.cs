namespace DeadCellsMultiplayerX.Server.Session.Native;

using dc;
using DeadCellsMultiplayerX.Server.Events;
using DeadCellsMultiplayerX.Server.Session.Native.Levels;
using DeadCellsMultiplayerX.Server.Worker;
using Microsoft.VisualStudio.Threading;
using ModCore.Events;

internal sealed class ServerGameLoader(ServerGameSession session, ServerSave save, ServerLevelLoader levels)
{
    private readonly TaskCompletionSource published = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? loading;

    internal Task Loading => this.loading ?? Task.CompletedTask;

    internal Task LoadOnceAsync(byte[] data) => this.loading ??= this.LaunchAsync(data);

    private async Task LaunchAsync(byte[] data)
    {
        var token = session.DisposeToken;

        await save.WriteAsync(data, token).ConfigureAwait(false);
        await session.GameContext;
        token.ThrowIfCancellationRequested();
        levels.ExpectInitialLevel();
        Main.Class.ME.launchGame(new LaunchMode.NewGame(false, false), null, null);
        await levels.WaitForEntryAsync();
        await session.GameContext;
        token.ThrowIfCancellationRequested();

        Main.Class.ME.writeSave();
        // Main.update retries delayed saves once prepareSave succeeds.
        while (Main.Class.ME.waitToSave)
        {
            await Task.Delay(1, token).ConfigureAwait(false);
            await session.GameContext;
            token.ThrowIfCancellationRequested();
        }

        var savedGame = await save.ReadAsync(token).ConfigureAwait(false);
        await session.GameContext;
        levels.BeginSimulation();
        EventSystem.BroadcastEvent<IOnServerGameReady, byte[]>(savedGame);
        this.published.TrySetResult();
    }

    internal async Task<byte[]> ReadSavedGameAsync(CancellationToken token)
    {
        await this.published.Task.WaitAsync(token).ConfigureAwait(false);
        return await save.ReadAsync(token).ConfigureAwait(false);
    }
}
