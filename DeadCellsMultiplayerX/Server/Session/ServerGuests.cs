namespace DeadCellsMultiplayerX.Server.Session;

using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Server.Events;
using DeadCellsMultiplayerX.Server.Session.Rpc;
using Microsoft.VisualStudio.Threading;
using ModCore.Events;
using Nerdbank.Streams;

internal sealed class ServerGuests : IOnServerGameReady, IOnServerLevelEntered, System.IAsyncDisposable
{
    private readonly ServerGameSession session;
    private readonly Dictionary<string, ServerGuestConnection> guests = [with(StringComparer.Ordinal)];
    private readonly HashSet<ServerGuestConnection> connections = [];
    private byte[]? initialSave;

    internal ServerGuests(ServerGameSession session)
    {
        this.session = session;
        EventSystem.AddReceiver(this);
    }

    internal IEnumerable<ServerGuestConnection> Connected => this.guests.Values.Where(g => g.Registered && !g.IsDisposed);

    internal async Task<bool> AcceptAsync(MultiplexingStream.Channel channel, Stream stream, string guid, bool isOwner)
    {
        await this.session.GameContext;
        var rejected = this.session.IsDisposed || string.IsNullOrWhiteSpace(guid) || this.guests.ContainsKey(guid);
        if (rejected)
        {
            return false;
        }

        var guest = new ServerGuestConnection(this.session, stream, channel, guid, isOwner);
        this.connections.Add(guest);
        this.guests.Add(guid, guest);
        try
        {
            guest.Listen();
        }
        catch (Exception ex)
        {
            this.session.Logger.Error(ex, "Failed to start guest {Guid}", guid);
            guest.Dispose();
        }
        return true;
    }

    internal void Joined(ServerGuestConnection guest)
    {
        EventSystem.BroadcastEvent<IOnServerGuestConnected, ServerGuestConnection>(guest);
        if (this.initialSave != null)
        {
            guest.NotifyInitialLevel(this.initialSave);
        }
    }

    internal void Remove(ServerGuestConnection guest)
    {
        this.guests.Remove(guest.ConnectionGuid);
        var leavingWorld = guest.Registered && !this.session.IsDisposed;
        if (leavingWorld)
        {
            EventSystem.BroadcastEvent<IOnServerGuestDisconnected, string>(guest.ConnectionGuid);
        }
    }

    internal void Closed(ServerGuestConnection guest) => this.connections.Remove(guest);

    void IOnServerGameReady.OnServerGameReady(byte[] savedGame)
    {
        this.initialSave = savedGame;
        foreach (var guest in this.Connected.ToArray())
        {
            guest.NotifyInitialLevel(savedGame);
        }
    }

    void IOnServerLevelEntered.OnServerLevelEntered(LevelTransitionCommand command)
    {
        this.initialSave = null;
        foreach (var guest in this.Connected.ToArray())
        {
            guest.NotifyNextLevel(command);
        }
    }

    internal void Broadcast(IReadOnlyList<WorldFrame> history)
    {
        foreach (var guest in this.Connected.ToArray())
        {
            guest.SendFrames(history);
        }
    }

    public async ValueTask DisposeAsync()
    {
        EventSystem.RemoveReceiver(this);
        await Task.WhenAll(this.connections.ToArray().Select(guest => guest.DisposeAsync().AsTask()));
        this.initialSave = null;
    }
}
