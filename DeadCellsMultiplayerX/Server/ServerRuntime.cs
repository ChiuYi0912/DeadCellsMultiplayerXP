namespace DeadCellsMultiplayerX.Server;

using dc.libs.heaps.slib;
using dc.pr;
using DeadCellsMultiplayerX.Bytecode;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Server.Session;
using HashlinkNET.Bytecode;
using HaxeProxy.Runtime;
using Microsoft.VisualStudio.Threading;
using ModCore;
using ModCore.Events.Interfaces.Game;
using ModCore.Events.Interfaces.VM;
using Serilog;

internal sealed class ServerRuntime : Module<ServerRuntime>,
    IOnModifyingHlCode,
    IOnBeforeGameInit,
    IOnGameExit,
    IDisposable
{
    /// <summary>
    /// 服务器入口点
    /// </summary>
    public static void Entrypoint()
    {
        _ = new ServerRuntime();

        // 启动游戏
        System.Type.GetType("ModCore.Startup, ModCore", true)!
            .GetMethod("StartGame")!
            .CreateDelegate<Func<int>>()
            ();
    }

    internal bool HasWorkerPatches { get; private set; }

    void IOnModifyingHlCode.OnModifyingHlCode(HlCode code)
    {
        ServerBytecode.Rewrite(code);
        this.HasWorkerPatches = true;
        Serilog.Log.Information("Installed Worker bytecode for Entity visibility and window mode");
    }

    void IOnBeforeGameInit.OnBeforeGameInit() => this.Init();

    public Thread? GameThread { get; private set; }

    private static readonly ILogger Log = Serilog.Log.ForContext("SourceContext", "ServerRuntime");
    private readonly HookGroup hooks = new();
    private Task? sessionTask;
    private Task? shutdownTask;

    internal ServerSession? Session { get; private set; }
    internal WorldCoordinator? Worlds { get; private set; }
    internal bool IsStopping { get; private set; }

    /// <summary>
    /// 临时存档路径。
    /// </summary>
    internal string SavePath { get; } = Path.GetTempFileName();

    /// <summary>
    /// 在 TitleScreen 创建会话后挂载。
    /// </summary>
    private void StartServerSession(Hook_TitleScreen.orig_initTitleScreen orig, TitleScreen self, SpriteLib titleLib, Ref<int> bgType)
    {
        orig(self, titleLib, bgType);

        var isStoppingOrHasSession = this.IsStopping || this.Session != null;
        if (isStoppingOrHasSession)
        {
            return;
        }

        var newSession = new ServerSession();
        var worlds = new WorldCoordinator(newSession, this.SavePath);
        this.Session = newSession;
        this.Worlds = worlds;
        this.sessionTask = this.ObserveSessionAsync(newSession, worlds);
    }

    private async Task ObserveSessionAsync(ServerSession session, WorldCoordinator worlds)
    {
        try
        {
            await session.Init(worlds);
        }
        catch (OperationCanceledException) when (session.IsDisposed) { }
        catch (Exception ex)
        {
            Log.Error(ex, "Server session init failed");
            session.Dispose();
        }

        // Keep the session reachable by hooks until native and transport cleanup finishes.
        await session.Completion;
        await worlds.DisposeAsync();
        await session.GameContext;
        if (ReferenceEquals(this.Session, session))
        {
            this.Session = null;
            this.Worlds = null;
        }
    }

    /// <summary>
    /// 初始化服务器
    /// </summary>
    internal void Init()
    {
        this.GameThread = Thread.CurrentThread;

        // Install save isolation before Options.load reads native settings.
        new WorkerEnvironment(this.SavePath).Configure(this.hooks, this.HasWorkerPatches);
        this.hooks.Subscribe(
            () => Hook_TitleScreen.initTitleScreen += this.StartServerSession,
            () => Hook_TitleScreen.initTitleScreen -= this.StartServerSession);

        // 避免影响本地配置
        AppDomain.CurrentDomain.ProcessExit += this.OnProcessExit;

        Log.Information("Server hooks installed.");
    }

    void IOnGameExit.OnGameExit() => this.Dispose();

    private void OnProcessExit(object? sender, EventArgs e)
    {
        var currentThreadMatchesGameThread = Thread.CurrentThread == this.GameThread;
        if (currentThreadMatchesGameThread)
        {
            this.Dispose();
            return;
        }

        // Queue session and hook teardown together, so hooks remain installed until
        // native cleanup finishes. Never wait here: the game loop may have stopped.
        this.Session?.GameContext.Post(_ => this.Dispose(), null);
    }

    /// <summary>
    /// The server worker is a process-scoped singleton.  Explicit teardown is
    /// still required for a normal game exit (IOnGameExit / ProcessExit); a
    /// host-side Process.Kill() is the process-level fallback.
    /// </summary>
    public void Dispose()
    {
        var currentThreadDiffersFromGameThread = Thread.CurrentThread != this.GameThread;
        if (currentThreadDiffersFromGameThread)
        {
            throw new InvalidOperationException("Server native teardown must run on the game thread.");
        }
        var hasShutdownTask = this.shutdownTask != null;
        if (hasShutdownTask)
        {
            return;
        }

        this.IsStopping = true;
        this.shutdownTask = this.FinishShutdownAsync();
    }

    private async Task FinishShutdownAsync()
    {
        var session = this.Session;
        this.Worlds?.Dispose();
        if (session != null)
        {
            await session.DisposeAsync();
            if (this.sessionTask != null)
            {
                await this.sessionTask;
            }

            await session.GameContext;
        }
        this.hooks.Dispose();
        AppDomain.CurrentDomain.ProcessExit -= this.OnProcessExit;
    }
}
