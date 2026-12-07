namespace DeadCellsMultiplayerX.Client.Session;

using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using dc.pr;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.Session.Host;
using DeadCellsMultiplayerX.Client.UI;
using DeadCellsMultiplayerX.Foundation.Processes;
using DeadCellsMultiplayerX.Networking.Transport.Quic;
using Hashlink.Virtuals;
using HaxeProxy.Runtime;
using ModCore;
using ModCore.Utilities;
using Microsoft.VisualStudio.Threading;

internal sealed partial class ClientRuntime : Module<ClientRuntime>
{
    /// <summary>
    /// 服务端 Worker 启动器；由 Composition 注入
    /// </summary>
    private IServerProcessLauncher? serverProcessLauncher;

    /// <summary>
    /// 进程级 Hook 的租约
    /// </summary>
    private readonly HookGroup hooks = new();

    private readonly SemaphoreSlim startGate = new(1, 1);
    private CancellationTokenSource? pendingStart;
    private long startGeneration;

    /// <summary>
    /// 当前的 Guest Client 实例
    /// </summary>
    public GuestClient? CurrentGuestClient { get; internal set; }

    /// <summary>
    /// 当前的 Host Client 实例
    /// </summary>
    public HostClient? CurrentHostClient { get; internal set; }

    /// <summary>
    /// 连接大厅
    /// </summary>
    public LobbyMenuX? LobbyMenu { get; internal set; }

    //初始化客户端
    public void Init(IServerProcessLauncher launcher)
    {
        this.serverProcessLauncher = launcher;

        AppDomain.CurrentDomain.ProcessExit += this.OnProcessExit;
        this.RegisterHooks(this.hooks);
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        this.hooks.Dispose();
    }

    public void CleanupClient()
    {
        this.pendingStart?.Cancel();
        var guest = this.CurrentGuestClient;
        var host = this.CurrentHostClient;
        guest?.Dispose();
        _ = this.CleanupClientsAsync(guest, host);
    }

    private Task CleanupClientsAsync(GuestClient? guest, HostClient? host)
        => ObserveClientOperationAsync(this.RunClientCleanupAsync(guest, host), "cleanup");

    private async Task RunClientCleanupAsync(GuestClient? guest, HostClient? host)
    {
        try
        {
            if (guest != null)
            {
                await guest.DisposeAsync();
            }
        }
        finally
        {
            await ModCore.Modules.Game.SynchronizationContext;

            if (ReferenceEquals(this.CurrentGuestClient, guest))
            {
                this.CurrentGuestClient = null;
            }

            this.DisposeHost(host);
        }
    }

    private void DisposeHost(HostClient? host)
    {
        try
        {
            host?.Dispose();
        }
        catch (Exception ex) { Logger.Warning(ex, "Host cleanup failed"); }
        finally
        {
            if (ReferenceEquals(this.CurrentHostClient, host))
            {
                this.CurrentHostClient = null;
            }
        }
    }

    public async Task StartHost(string ip, int port, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref this.startGeneration);
        await this.startGate.WaitAsync(cancellationToken);
        using var start = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        this.pendingStart = start;
        await this.StartHostCoreAsync(ip, port, start.Token).ContinueWith(
            this.OnHostStartCompletedAsync,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default).Unwrap().ContinueWith(
            this.OnStartCompleted,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default).Unwrap();
    }

    private async Task StartHostCoreAsync(string ip, int port, CancellationToken cancellationToken)
    {
        await this.CleanupClientsAsync(this.CurrentGuestClient, this.CurrentHostClient);
        await ModCore.Modules.Game.SynchronizationContext;
        cancellationToken.ThrowIfCancellationRequested();
        var launcher = this.serverProcessLauncher
            ?? throw new InvalidOperationException("ClientRuntime.Init requires a server process launcher.");
        var listener = new QuicNetworkListener(ip, port);
        try
        {
            await listener.Init();
            cancellationToken.ThrowIfCancellationRequested();
            this.CurrentHostClient = new HostClient(listener, default, launcher);
        }
        catch
        {
            await listener.DisposeAsync();
            throw;
        }
        await this.CurrentHostClient.Init();
        cancellationToken.ThrowIfCancellationRequested();
        await this.StartGuestCoreAsync(ip, port, null, cancellationToken);
    }

    private async Task OnHostStartCompletedAsync(Task startup)
    {
        if (!startup.IsCompletedSuccessfully)
        {
            // Observe the startup fault before rollback can fail.
            _ = startup.Exception;
            await ModCore.Modules.Game.SynchronizationContext;
            await this.CleanupClientsAsync(this.CurrentGuestClient, this.CurrentHostClient);
        }

        await startup.ConfigureAwait(false);
    }

    public async Task StartGuest(string ip, int port, string? playerName = null,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref this.startGeneration);
        await this.startGate.WaitAsync(cancellationToken);
        using var start = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        this.pendingStart = start;
        await this.StartGuestCoreAsync(ip, port, playerName, start.Token).ContinueWith(
            this.OnStartCompleted,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default).Unwrap();
    }

    private Task OnStartCompleted(Task startup)
    {
        this.pendingStart = null;
        this.startGate.Release();
        return startup;
    }

    private async Task StartGuestCoreAsync(string ip, int port, string? playerName,
        CancellationToken cancellationToken)
    {
        await ModCore.Modules.Game.SynchronizationContext;
        var previous = this.CurrentGuestClient;
        if (previous != null)
        {
            if (!previous.IsDisposed)
            {
                throw new InvalidOperationException("A guest is already connected.");
            }

            await this.CleanupClientsAsync(previous, this.CurrentHostClient);
            await ModCore.Modules.Game.SynchronizationContext;
        }
        var connection = await QuicNetworkConnect.Connect(ip, port, cancellationToken);
        GuestClient? guest = null;
        try
        {
            await ModCore.Modules.Game.SynchronizationContext;
            cancellationToken.ThrowIfCancellationRequested();
            guest = new GuestClient(connection, ModCore.Modules.Game.SynchronizationContext);
            guest.Stopping += this.OnGuestStopping;
            this.CurrentGuestClient = guest;
            await guest.JoinLobbyAsync(string.IsNullOrEmpty(playerName) ? Environment.UserName : playerName,
                cancellationToken);
        }
        catch
        {
            if (guest != null)
            {
                await guest.DisposeAsync();
            }
            else
            {
                await connection.DisposeAsync();
            }

            await ModCore.Modules.Game.SynchronizationContext;

            if (ReferenceEquals(this.CurrentGuestClient, guest))
            {
                this.CurrentGuestClient = null;
            }

            throw;
        }
    }

    private void OnGuestStopping(GuestClient guest, bool returnToMenu)
        => _ = ObserveClientOperationAsync(
            this.HandleGuestStoppingAsync(guest, returnToMenu, this.startGeneration),
            "guest stop notification");

    private async Task HandleGuestStoppingAsync(GuestClient guest, bool returnToMenu, long generation)
    {
        await guest.DisposeAsync();
        await ModCore.Modules.Game.SynchronizationContext;

        if (!ReferenceEquals(this.CurrentGuestClient, guest))
        {
            return;
        }

        this.CurrentGuestClient = null;
        this.DisposeHost(this.CurrentHostClient);

        if (returnToMenu && generation == this.startGeneration)
        {
            dc.Boot.Class.ME.returnToMainMenu();
        }
    }

    private static Task ObserveClientOperationAsync(Task task, string operation)
        => task.ContinueWith(
            completed =>
            {
                if (completed.IsFaulted)
                {
                    Logger.Warning(completed.Exception, "Client {Operation} failed", operation);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    #region Menu

    private void OpenLobby()
    {
        if (this.LobbyMenu != null && !this.LobbyMenu.IsDisposed)
        {
            return;
        }

        this.LobbyMenu = new LobbyMenuX(
            client: this,
            titleScreen: TitleScreen.Class.ME
        );
    }

    public static virtual_cb_help_inter_isEnable_t_<bool> BuildMenuChild(
    string text, HlAction cb, string? help = null, bool? isEnable = null, int color = 0xFFFFFF) => TitleScreen.Class.ME.addMenu(text.AsHaxeString(), cb,
            help?.AsHaxeString(), isEnable, Ref<int>.From(ref color));
    #endregion
}
