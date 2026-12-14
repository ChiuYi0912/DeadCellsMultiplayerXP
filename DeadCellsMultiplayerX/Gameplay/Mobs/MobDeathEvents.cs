namespace DeadCellsMultiplayerX.Gameplay.Mobs;

using dc.en;
using ModCore.Events;

[Event]
internal interface IOnMobDeathRequested : IEventReceiver
{
    EventResult<bool> ShouldSuppressMobDeath(Mob mob);
}

[Event]
internal interface IOnMobDying : IEventReceiver
{
    void OnMobDying(MobDeathContext death);
}

[Event]
internal interface IOnMobDied : IEventReceiver
{
    void OnMobDied(Mob mob);
}

[Event]
internal interface IOnExtendedMobDropCapture : IEventReceiver
{
    void OnExtendedMobDropCapture(MobDeathContext death);
}
