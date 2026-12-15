namespace DeadCellsMultiplayerX.Client.Guest.Session.Native;

using dc.en;
using dc.pr;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels;
using DeadCellsMultiplayerX.Client.Integration.Events;
using DeadCellsMultiplayerX.Client.UI.DebugTools;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Entities;
using HaxeProxy.Runtime;
using ModCore.Events;

internal sealed class GuestGameLifetime : IAsyncDisposable
{
    private readonly GuestGameSession session;
    private readonly HookGroup hooks = new();
    internal GuestLevelLoader Levels { get; }
    internal GuestGameLoader Loader { get; }
    private HeroInitialization? heroInitialization;

    private sealed record HeroInitialization(Game Game, HlAction<Hero> Callback);

    internal GuestGameLifetime(GuestGameSession session, CancellationToken stopToken)
    {
        this.session = session;
        this.Loader = new(session.GameContext, stopToken);
        this.Levels = new(session);
        LevelPowers.Observe(this.hooks);
#if DEBUG
        this.hooks.Add(new DebugHUD(session));
#endif
        this.hooks.Subscribe(
            () => Hook_Game.onDispose += this.Hook_Game_onDispose,
            () => Hook_Game.onDispose -= this.Hook_Game_onDispose
        );

        this.hooks.Subscribe(
            () => Hook_Game.init += this.Hook_Game_init,
            () => Hook_Game.init -= this.Hook_Game_init
        );
    }

    public async ValueTask DisposeAsync()
    {
        this.DetachHeroSignal();
        var levels = this.Levels.DisposeAsync();
        this.hooks.Dispose();
        this.Loader.Dispose();
        await levels;
    }

    private void DetachHeroSignal()
    {
        this.heroInitialization?.Game.gameSignals.heroInitDone.remove(this.heroInitialization.Callback);
        this.heroInitialization = null;
    }

    private void Hook_Game_init(Hook_Game.orig_init orig, Game self)
    {
        orig(self);
        if (this.session.IsDisposed)
        {
            return;
        }

        this.DetachHeroSignal();
        var callback = new HlAction<Hero>(hero =>
        {
            var isCurrentGameActive = !this.session.IsDisposed && this.heroInitialization?.Game == self;
            if (isCurrentGameActive)
            {
                EventSystem.BroadcastEvent<IOnLocalHeroInitDone, Hero>(hero);
            }
        });
        this.heroInitialization = new(self, callback);

        self.infection.destroy();
        self.gameSignals.heroInitDone.add(callback, null, null, null);
        EventSystem.BroadcastEvent<IOnGuestGameInitialized, GuestGameSession>(this.session);
    }

    private void Hook_Game_onDispose(Hook_Game.orig_onDispose orig, Game self)
    {
        var ownsGame = this.heroInitialization?.Game == self;
        if (ownsGame)
        {
            this.DetachHeroSignal();
        }

        orig(self);

        var didEndCurrentGame = ownsGame && !this.session.IsDisposed;
        if (didEndCurrentGame)
        {
            this.session.LeaveGame();
        }
    }
}
