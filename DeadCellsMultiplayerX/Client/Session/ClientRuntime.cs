namespace DeadCellsMultiplayerX.Client.Session;

using DeadCellsMultiplayerX.Client.Integration.Events;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.Session.Host;
using DeadCellsMultiplayerX.Foundation.Processes;
using DeadCellsMultiplayerX.Networking.Transport.Quic;
using Microsoft.VisualStudio.Threading;
using ModCore;
using ModCore.Events;

internal sealed class ClientRuntime(IServerProcessLauncher serverProcessLauncher) : Module<ClientRuntime>
{
    private readonly SemaphoreSlim connectionGate = new(1, 1);

    private long startGeneration;

    public GuestClient? CurrentGuestClient { get; private set; }
    public HostClient? CurrentHostClient { get; private set; }

    public Task StartHost(string ip, int port, CancellationToken cancellationToken = default)
        => this.StartAsync(ip, port, playerName: null, hosting: true, cancellationToken);

    public Task StartGuest(string ip, int port, string? playerName = null,
        CancellationToken cancellationToken = default)
        => this.StartAsync(ip, port, playerName, hosting: false, cancellationToken);

    private async Task StartAsync(string ip, int port, string? playerName, bool hosting,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref this.startGeneration);
        await this.connectionGate.WaitAsync(cancellationToken);
        try
        {
            await ModCore.Modules.Game.SynchronizationContext;
            var alreadyConnected = !hosting && this.CurrentGuestClient is { IsDisposed: false };
            if (alreadyConnected)
            {
                throw new InvalidOperationException("A guest is already connected.");
            }

            await this.CloseClientsAsync();
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (hosting)
                {
                    await this.OpenHostAsync(ip, port, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                await this.JoinLobbyAsync(ip, port, playerName, cancellationToken);
            }
            catch
            {
                await this.CloseClientsAsync();
                throw;
            }
        }
        finally
        {
            this.connectionGate.Release();
        }
    }

    private async Task OpenHostAsync(string ip, int port, CancellationToken cancellationToken)
    {
        var listener = new QuicNetworkListener(ip, port);
        HostClient host;
        try
        {
            await listener.Init();
            cancellationToken.ThrowIfCancellationRequested();
            host = new HostClient(listener, default, serverProcessLauncher);
        }
        catch
        {
            await listener.DisposeAsync();
            throw;
        }

        this.CurrentHostClient = host;
        await host.Init();
    }

    private async Task JoinLobbyAsync(string ip, int port, string? playerName, CancellationToken cancellationToken)
    {
        var connection = await QuicNetworkConnect.Connect(ip, port, cancellationToken);
        GuestClient guest;
        try
        {
            await ModCore.Modules.Game.SynchronizationContext;
            cancellationToken.ThrowIfCancellationRequested();
            guest = new GuestClient(connection, ModCore.Modules.Game.SynchronizationContext);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        guest.Stopping += this.OnGuestStopping;
        this.CurrentGuestClient = guest;
        var name = string.IsNullOrEmpty(playerName) ? Environment.UserName : playerName;
        await guest.JoinLobbyAsync(name, cancellationToken);
    }

    private async void OnGuestStopping(GuestClient guest, bool returnToMenu)
    {
        var generation = Volatile.Read(ref this.startGeneration);
        await this.connectionGate.WaitAsync();
        try
        {
            await ModCore.Modules.Game.SynchronizationContext;
            var isPreviousGuest = !ReferenceEquals(this.CurrentGuestClient, guest);
            if (isPreviousGuest)
            {
                return;
            }

            await this.CloseClientsAsync();
            var shouldReturnToMenu = returnToMenu && generation == Volatile.Read(ref this.startGeneration);
            EventSystem.BroadcastEvent<IOnClientConnectionClosed, bool>(shouldReturnToMenu);
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Client stop failed");
        }
        finally
        {
            this.connectionGate.Release();
        }
    }

    private async Task CloseClientsAsync()
    {
        var guest = this.CurrentGuestClient;
        if (guest != null)
        {
            guest.Stopping -= this.OnGuestStopping;
            try
            {
                await guest.DisposeAsync();
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "Guest cleanup failed");
            }

            await ModCore.Modules.Game.SynchronizationContext;
            this.CurrentGuestClient = null;
        }

        var host = this.CurrentHostClient;
        this.CurrentHostClient = null;
        try
        {
            host?.Dispose();
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Host cleanup failed");
        }
    }
}
