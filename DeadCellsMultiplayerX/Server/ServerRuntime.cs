namespace DeadCellsMultiplayerX.Server;

using dc.libs.heaps.slib;
using dc.pr;
using DeadCellsMultiplayerX.Bytecode;
using DeadCellsMultiplayerX.Server.Worker;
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
        Type.GetType("ModCore.Startup, ModCore", true)!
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
    private WorkerEnvironment? environment;
    internal ServerGameSession? Session { get; private set; }
    internal bool IsStopping { get; private set; }

    private void StartServerSession(Hook_TitleScreen.orig_initTitleScreen orig, TitleScreen self, SpriteLib titleLib, Ref<int> bgType)
    {
        orig(self, titleLib, bgType);

        var isStoppingOrHasSession = this.IsStopping || this.Session != null;
        if (isStoppingOrHasSession)
        {
            return;
        }

        this.Session = new ServerGameSession(this.environment!.Save);
        _ = this.ObserveSessionAsync(this.Session);
    }

    private async Task ObserveSessionAsync(ServerGameSession session)
    {
        await session.Completion.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await session.GameContext;
        if (session.Completion.Exception is { } failure)
        {
            Log.Error(failure, "Server game session cleanup failed");
        }
#if DEBUG
        var testServer = Environment.GetEnvironmentVariable("DCMP_LOCAL_TEST_SERVER") == "1";
        if (testServer)
        {
            Diagnostics.DebugServerLifetime.OnStopped(session);
        }
#endif
        this.Session = null;
        if (!this.IsStopping)
        {
            Log.Information("Server game session stopped");
            dc.hxd.System.Class.exit();
        }
    }

    internal void Init()
    {
        this.GameThread = Thread.CurrentThread;

        // Install save isolation before Options.load reads native settings.
        this.environment = new WorkerEnvironment(this.HasWorkerPatches);
        Hook_TitleScreen.initTitleScreen += this.StartServerSession;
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
        if (this.IsStopping)
        {
            return;
        }

        this.IsStopping = true;
        Hook_TitleScreen.initTitleScreen -= this.StartServerSession;
        AppDomain.CurrentDomain.ProcessExit -= this.OnProcessExit;
        _ = this.ShutdownAsync();
    }

    private async Task ShutdownAsync()
    {
        if (this.Session is { } session)
        {
            await session.DisposeAsync();
            await session.GameContext;
        }
        this.environment?.Dispose();
    }
}
