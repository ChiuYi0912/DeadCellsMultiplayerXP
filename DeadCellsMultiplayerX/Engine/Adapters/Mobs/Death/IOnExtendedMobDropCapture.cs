namespace DeadCellsMultiplayerX.Engine.Adapters.Mobs.Death;

using ModCore.Events;

[Event]
internal interface IOnExtendedMobDropCapture : IEventReceiver
{
    void OnExtendedMobDropCapture(MobDeathContext death);
}
