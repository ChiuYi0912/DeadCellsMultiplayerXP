namespace DeadCellsMultiplayerX.Client.Guest.Session.Recording;

using dc.en;
using dc;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using ModCore.Events;

[Event]
internal interface IOnHeroGenerationChanged : IEventReceiver
{
    internal readonly record struct Change(LocalHeroRecorder Source, bool EpochChanged);
    void OnHeroGenerationChanged(Change change);
}

[Event]
internal interface IOnHeroVisualEffect : IEventReceiver
{
    internal readonly record struct Sample(LocalHeroRecorder Source, Hero Hero, HeroVisualEffectData Effect);
    void OnHeroVisualEffect(Sample sample);
}

[Event]
internal interface IOnHeroEmitterTracked : IEventReceiver
{
    internal readonly record struct Emitter(HeroAttackOrigins Source, Entity Entity);
    void OnHeroEmitterTracked(Emitter emitter);
}

[Event]
internal interface IOnHeroAttackEnded : IEventReceiver
{
    internal readonly record struct Attack(HeroAttackOrigins Source, Hero? Owner);
    void OnHeroAttackEnded(Attack attack);
}
