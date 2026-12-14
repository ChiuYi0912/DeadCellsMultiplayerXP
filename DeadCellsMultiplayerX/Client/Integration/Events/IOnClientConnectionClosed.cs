namespace DeadCellsMultiplayerX.Client.Integration.Events;

using ModCore.Events;

[Event]
internal interface IOnClientConnectionClosed : IEventReceiver
{
    void OnClientConnectionClosed(bool returnToMenu);
}
