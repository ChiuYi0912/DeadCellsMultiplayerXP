namespace DeadCellsMultiplayerX.Server.Session.Native;

using dc.en;
using dc.pr;
using DeadCellsMultiplayerX.Server.Events;
using DeadCellsMultiplayerX.Server.Session.Native.Levels;
using DeadCellsMultiplayerX.Server.Worker;
using HaxeProxy.Runtime;
using ModCore.Events;

internal sealed class ServerGameLifetime : IAsyncDisposable
{
    private HeroInitialization? signal;

    private sealed record HeroInitialization(Game Game, HlAction<Hero> Callback);

    internal ServerGameLoader Loader { get; }
    internal ServerLevelLoader Levels { get; }

    internal ServerGameLifetime(ServerGameSession session, ServerSave save)
    {
        this.Levels = new(session);
        this.Loader = new(session, save, this.Levels);
        Hook_Game.init += this.OnGameCreated;
        Hook_Game.onDispose += this.OnGameDisposed;
    }

    private void OnGameCreated(Hook_Game.orig_init orig, Game game)
    {
        orig(game);
        this.Detach();
        var callback = new HlAction<Hero>(hero => EventSystem.BroadcastEvent<IOnHeroInitDone, Hero>(hero));
        this.signal = new(game, callback);
        game.gameSignals.heroInitDone.add(callback, null, null, null);
    }

    private void OnGameDisposed(Hook_Game.orig_onDispose orig, Game game)
    {
        if (this.signal?.Game == game)
        {
            this.Detach();
        }
        orig(game);
    }

    private void Detach()
    {
        this.signal?.Game.gameSignals.heroInitDone.remove(this.signal.Callback);
        this.signal = null;
    }

    public async ValueTask DisposeAsync()
    {
        this.Detach();
        Hook_Game.init -= this.OnGameCreated;
        Hook_Game.onDispose -= this.OnGameDisposed;
        this.Levels.Dispose();
        await Task.WhenAll(this.Loader.Loading, this.Levels.Loading).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
