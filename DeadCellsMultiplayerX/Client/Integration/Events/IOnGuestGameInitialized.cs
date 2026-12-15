namespace DeadCellsMultiplayerX.Client.Integration.Events;

using DeadCellsMultiplayerX.Client.Guest.Session;
using ModCore.Events;

[Event]
internal interface IOnGuestGameInitialized : IEventReceiver
{
    void OnGuestGameInitialized(GuestGameSession session);
}
