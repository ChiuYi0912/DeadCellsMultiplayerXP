namespace DeadCellsMultiplayerX;

using DeadCellsMultiplayerX.Diagnostics;
using System.Runtime.ExceptionServices;
using dc;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using ModCore.Events.Interfaces.Game;
using DeadCellsMultiplayerX.Composition;
using ModCore.Events.Interfaces;
using ModCore.Mods;
using ModCore.Modules;
using ModCore.Utilities;
#if DEBUG
using dc.en;
using HaxeProxy.Runtime;
using Serilog;
#endif

internal sealed class ModEntry(ModInfo info) : ModBase(info), IOnAfterLoadingAssets, IOnGameExit, IDisposable
{
    private readonly HookGroup hooks = new();

    public static ModEntry Instance { get; private set; } = null!;
    /// <summary>
    /// 初始化
    /// </summary>
    public override void Initialize()
    {
        Instance = this;

        // Process-wide fallback, including Release builds and the server worker.
        TaskScheduler.UnobservedTaskException += this.TaskScheduler_UnobservedTaskException;

#if DEBUG
        DebugLauncher.Init();
#endif

        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DCCM_MULTIPLAYER_NO_CLIENT")))
        {
            return;
        }

        Environment.SetEnvironmentVariable("DCCM_MULTIPLAYER_NO_CLIENT", "1");

#if DEBUG
        //UseCSharpHeroPostUpdate(this.Logger);
#endif
        ClientCompositionRoot.Start();

        GetText.Instance.RegisterMod("DeadCellsMultiplayerX");

        //可以捕获到奇怪的报错
#if DEBUG
        this.hooks.Subscribe(
            () => Hook_Boot.mainLoop += this.Hook_Boot_mainLoop,
            () => Hook_Boot.mainLoop -= this.Hook_Boot_mainLoop);
#endif
    }

#if DEBUG
    internal static void UseCSharpHeroPostUpdate()
    {
        var method = typeof(Hero).GetMethod(nameof(Hero.postUpdate), System.Type.EmptyTypes);
        HaxeProxyUtils.UseCSharpVersionCode(method!, throwOnCompiled: false);
    }
#endif

    void IOnGameExit.OnGameExit() => this.Dispose();

    public void Dispose()
    {
        this.hooks.Dispose();
        GC.SuppressFinalize(this);
    }

    private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();
        this.Logger.Error(e.Exception, "Unobserved task exception");
    }

    private void Hook_Boot_mainLoop(Hook_Boot.orig_mainLoop orig, Boot self)
    {
        try
        {
            orig(self);
        }
        catch (Exception ex)
        {
            this.Logger.Error("{ex}", ex);
            //System.Diagnostics.Debugger.Break();
            ExceptionDispatchInfo.Capture(ex).Throw();
            throw;
        }
    }

    void IOnAfterLoadingAssets.OnAfterLoadingAssets()
    {
        var res = this.Info.ModRoot.GetFilePath("res.pak");
        FsPak.Instance.FileSystem.loadPak(res.AsHaxeString());
    }
}
