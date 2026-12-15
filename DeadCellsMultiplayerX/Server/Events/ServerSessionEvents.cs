namespace DeadCellsMultiplayerX.Server.Events;

using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Server.Session.Rpc;
using ModCore.Events;

[Event]
internal interface IOnServerGameReady : IEventReceiver
{
    void OnServerGameReady(byte[] savedGame);
}

[Event]
internal interface IOnServerLevelEntered : IEventReceiver
{
    void OnServerLevelEntered(LevelTransitionCommand command);
}

[Event]
internal interface IOnServerGuestConnected : IEventReceiver
{
    void OnServerGuestConnected(ServerGuestConnection guest);
}

[Event]
internal interface IOnServerGuestDisconnected : IEventReceiver
{
    void OnServerGuestDisconnected(string guid);
}
