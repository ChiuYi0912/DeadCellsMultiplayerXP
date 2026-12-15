namespace DeadCellsMultiplayerX.Client.Integration.Events;

using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels;
using ModCore.Events;

[Event]
internal interface IOnGuestLevelEntered : IEventReceiver
{
    void OnGuestLevelEntered(GuestLevelLoader levels);
}
