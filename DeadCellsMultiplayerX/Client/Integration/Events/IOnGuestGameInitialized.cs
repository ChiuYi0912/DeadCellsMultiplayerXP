namespace DeadCellsMultiplayerX.Client.Integration.Events;

using DeadCellsMultiplayerX.Client.Session.Guest;
using ModCore.Events;

[Event]
internal interface IOnGuestGameInitialized : IEventReceiver
{
    void OnGuestGameInitialized(GuestGameSession session);
}
