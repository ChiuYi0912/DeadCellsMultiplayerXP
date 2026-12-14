namespace DeadCellsMultiplayerX.Client.Integration.Events;

using dc.pr;
using ModCore.Events;

/// <summary>Raised once per guest session after native save loading and removal of entities replicated by the server.</summary>
[Event]
internal interface IOnGuestSaveLoaded : IEventReceiver
{
    void OnGuestSaveLoaded(Game game);
}
