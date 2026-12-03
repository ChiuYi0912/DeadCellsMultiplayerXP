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
using DeadCellsMultiplayerX.Engine.Utilities;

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
            game.gameSignals.heroInitDone.remove(callback);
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

        orig(self);

        if (ownsGame && !this.host.IsStopping)
        {
            this.host.Quit();
        }
    }

    private void Hook__LevelTransition___constructor__(Hook__LevelTransition.orig___constructor__ orig, LevelTransition self, String mainId, LevelMap map, int? linkId, CPoint heroPosAfterBossRuneReload, Ref<bool> noLoadingData)
    {
        if (mainId is null || this.host.IsStopping || this.host.IsInitialLoading)
        {
            orig(self, mainId, map, linkId, heroPosAfterBossRuneReload, noLoadingData);
            LevelUtils.CaptureSubLevelIndices(Game.Class.ME);
            return;
        }

        var levelId = mainId.ToString() ?? string.Empty;
        var authorized = this.host.AuthorizedLevelId;

        if (authorized == null)
        {
            this.host.SubmitLevelVote(levelId).ContinueWith(
                t => this.LogVoteFailure(t, levelId),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );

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
        LevelUtils.CaptureSubLevelIndices(context.Value.Game);
        this.host.OnLevelConstructed(context.Value.Generation, self, context.Value.Game, levelId);
    }

    private static void Hook_LevelTransition_loadNewLevel(Hook_LevelTransition.orig_loadNewLevel _, LevelTransition self)
        => NativeLevelTransition.Load(self);

    private void LogVoteFailure(Task t, string levelId)
    {
        if (!t.IsFaulted && !t.IsCanceled)
        {
            return;
        }

        var ex = t.Exception?.InnerException ?? new TaskCanceledException(t);

        if (this.host.IsStopping)
        {
            Dialog.ReportError(ex.ToString(), "Level vote canceled during exit");
        }
        else
        {
            Dialog.ReportError(ex.ToString(), $"Level vote failed; still waiting for server selection: {levelId}");
        }
    }
}
