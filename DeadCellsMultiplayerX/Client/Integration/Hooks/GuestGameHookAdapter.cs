namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

using DeadCellsMultiplayerX.Client.Integration.Events;
using DeadCellsMultiplayerX.Client.UI.DebugTools;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Engine.Adapters.Levels;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using HaxeProxy.Runtime;
using ModCore.Events;
using ModCore.Utilities;
using Serilog;
using dc.cine;
using dc.en;
using dc.level;
using dc.pr;
using dc.tool;
using dc;

internal sealed class GuestGameHookAdapter(IGuestGameHookHost host, ILogger logger) : IDisposable
{
    private readonly IGuestGameHookHost host = host;
    private readonly ILogger logger = logger;
    private Game? ownedGame;
    private HlAction<Hero>? heroInitialized;

    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_Game.onDispose += this.Hook_Game_onDispose,
            () => Hook_Game.onDispose -= this.Hook_Game_onDispose);

        group.Subscribe(
            () => Hook_Game.init += this.Hook_Game_init,
            () => Hook_Game.init -= this.Hook_Game_init);

        group.Subscribe(
            () => Hook_LevelTransition.loadNewLevel += Hook_LevelTransition_loadNewLevel,
            () => Hook_LevelTransition.loadNewLevel -= Hook_LevelTransition_loadNewLevel);

        group.Subscribe(
            () => Hook__LevelTransition.__constructor__ += this.Hook__LevelTransition___constructor__,
            () => Hook__LevelTransition.__constructor__ -= this.Hook__LevelTransition___constructor__);
    }
    public void Dispose() => this.RemovePreviousSignal();

    private void RemovePreviousSignal()
    {
        var game = this.ownedGame;
        var callback = this.heroInitialized;
        this.ownedGame = null;
        this.heroInitialized = null;
        if (game != null && callback != null)
        {
            try
            {
                game.gameSignals.heroInitDone.remove(callback);
            }
            catch (Exception ex)
            {
                this.logger.Warning(ex, "Guest hero signal unsubscribe failed");
            }
        }
    }

    private void Hook_Game_init(Hook_Game.orig_init orig, Game self)
    {
        orig(self);
        if (this.host.IsStopping)
        {
            return;
        }

        this.RemovePreviousSignal();
        this.ownedGame = self;
        this.logger.Information("Guest session Game.init");
        self.infection.destroy();
        this.heroInitialized = new HlAction<Hero>(hero =>
        {
            if (!this.host.IsStopping && this.ownedGame == self)
            {
                EventSystem.BroadcastEvent<IOnLocalHeroInitDone, Hero>(hero);
            }
        });
        self.gameSignals.heroInitDone.add(this.heroInitialized, null, null, null);
#if DEBUG
        dc.ui.Console.Class.ME.flags.set("area".AsHaxeString(), 1);
        DebugFlags.Set("netstat", true);
        DebugFlags.Set("entityLabels", true);
        DebugHUD.EnsureNative();
#endif
    }

    private void Hook_Game_onDispose(Hook_Game.orig_onDispose orig, Game self)
    {
        var ownsGame = this.ownedGame == self;
        if (ownsGame)
        {
            this.RemovePreviousSignal();
        }
        try
        { orig(self); }
        finally
        {
            // cleanUser before the initial launch disposes an unowned game.
            // Disposing our own game, even while it is loading, is an exit.
            if (ownsGame && !this.host.IsStopping)
            {
                this.host.Quit();
            }
        }
    }

    private void Hook__LevelTransition___constructor__(
        Hook__LevelTransition.orig___constructor__ orig,
        LevelTransition self,
        String mainId,
        LevelMap map,
        int? linkId,
        CPoint heroPosAfterBossRuneReload,
        Ref<bool> noLoadingData)
    {
        if (mainId is null || this.host.IsStopping || this.host.IsInitialLoading)
        {
            // Saved-game entry and sub-levels keep their native path.
            orig(self, mainId, map, linkId, heroPosAfterBossRuneReload, noLoadingData);
            return;
        }

        var levelId = mainId.ToString() ?? string.Empty;
        var authorized = this.host.AuthorizedLevelId;
        if (authorized == null)
        {
            _ = this.SubmitVoteAsync(levelId);
            return;
        }

        if (!string.Equals(levelId, authorized, StringComparison.Ordinal))
        {
            this.logger.Warning("Ignoring unauthorized level: {LevelId}; expected {Authorized}", levelId, authorized);
            return;
        }
        var context = this.host.TryBeginLevelTransition(self, levelId);
        if (context == null)
        {
            return;
        }

        orig(self, mainId, map, linkId, heroPosAfterBossRuneReload, noLoadingData);
        this.host.OnLevelConstructed(context.Value.Generation, self, context.Value.Game, levelId);
    }

    private static void Hook_LevelTransition_loadNewLevel(
        Hook_LevelTransition.orig_loadNewLevel _, LevelTransition self)
        => NativeLevelTransition.Load(self);

    private async Task SubmitVoteAsync(string levelId)
    {
        try
        {
            await this.host.SubmitLevelVote(levelId);
        }
        catch (Exception ex) when (this.host.IsStopping)
        {
            this.logger.Debug(ex, "Level vote canceled during exit");
        }
        catch (Exception ex)
        {
            // A failed response does not prove that the server rejected the vote.
            this.logger.Warning(ex, "Level vote failed; still waiting for server selection: {LevelId}", levelId);
        }
    }
}
