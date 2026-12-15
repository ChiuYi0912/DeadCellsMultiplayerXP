namespace DeadCellsMultiplayerX.Client.Guest.Session.Recording;

using System.Runtime.CompilerServices;
using dc.en;
using dc.tool.atk;
using dc.tool.skill;
using dc;
using ModCore.Events;

internal sealed record HeroAttack(long Id, int Generation);

internal sealed class HeroAttackOrigins(LocalHeroRecorder actions)
{
    private readonly ConditionalWeakTable<OldSkill, HeroAttack> skillActions = [];
    private readonly ConditionalWeakTable<Entity, EmitterOrigin> emitters = [];
    private sealed record EmitterOrigin(Hero Owner, int Generation, HeroAttack? Action);

    internal Hero? Owner { get; private set; }
    internal HeroAttack? Current
    {
        get => field?.Generation == actions.Generation ? field : null;
        private set;
    }

    internal void Clear()
    {
        this.skillActions.Clear();
        this.emitters.Clear();
        this.Current = null;
        this.Owner = null;
    }

    internal void Remember(OldSkill skill, HeroAttack action) => this.skillActions.AddOrUpdate(skill, action);
    internal void Forget(OldSkill skill) => this.skillActions.Remove(skill);

    internal HeroAttack? FromSkill(OldSkill? skill)
        => skill != null && this.skillActions.TryGetValue(skill, out var action) && action.Generation == actions.Generation
            ? action : null;

    internal HeroAttack? FromEmitter(Entity? entity)
        => entity != null && this.emitters.TryGetValue(entity, out var emitter) && emitter.Generation == actions.Generation
            ? emitter.Action : null;

    internal HeroAttack? FromHit(AttackData attack)
    {
        var fromEmitter = this.FromEmitter(attack.carrier) ?? this.FromEmitter(attack.source);
        var hasFromEmitter = fromEmitter != null;
        if (hasFromEmitter)
        {
            return fromEmitter;
        }
        var attackOrNotOwnsAttack = attack.source is Mob || !this.OwnsAttack(attack);
        if (attackOrNotOwnsAttack)
        {
            return null;
        }

        // An older projectile must never take the action ID of the weapon's current swing.
        return this.Current ?? (attack.carrier is null or Hero
            ? this.FromSkill(attack.sourceWeapon?.get_curSkill()) : null);
    }

    internal bool OwnsAttack(AttackData attack)
        => (attack.source is Hero hero && actions.IsLocalHero(hero))
            || (attack.sourceWeapon?.owner is Hero weaponOwner && actions.IsLocalHero(weaponOwner))
            || (attack.source is not (Mob or Hero) && (this.OwnsEmitterAttack(attack.source)
                || this.OwnsEmitterAttack(attack.carrier)));

    private bool OwnsEmitterAttack(Entity? entity)
        => entity is Bullet or Grenade or AnathemaProjectile or Active && this.EmitterOwner(entity) != null;

    private static bool IsWeaponVisualEntity(Entity entity) => entity is Bullet or Grenade or AnathemaProjectile or Active
        or Boomerang or ThrowingAxeEntity or CrossEntity or DiverseDeckLightningBall or Rod or TombstoneEntity or Caltrop;

    internal void TrackEmitter(Entity entity)
    {
        var hero = this.Owner;
        if (hero != null && IsWeaponVisualEntity(entity))
        {
            this.TrackEmitter(entity, hero);
        }
    }

    internal void TrackEmitter(Entity entity, Hero owner)
    {
        this.emitters.AddOrUpdate(entity, new EmitterOrigin(owner, actions.Generation, this.Current));
        EventSystem.BroadcastEvent<IOnHeroEmitterTracked, IOnHeroEmitterTracked.Emitter>(new(this, entity));
    }

    internal Hero? EmitterOwner(Entity? entity)
        => entity != null && this.emitters.TryGetValue(entity, out var emitter)
            && emitter.Generation == actions.Generation && actions.CanRecord(emitter.Owner) ? emitter.Owner : null;

    internal Hero? AttackOwner(AttackData attack)
    {
        if (attack.source is Hero hero)
        {
            return actions.CanRecord(hero) ? hero : null;
        }
        var isMobAttack = attack.source is Mob;
        if (isMobAttack)
        {
            return null;
        }

        var source = this.EmitterOwner(attack.source);
        var hasSource = source != null;
        if (hasSource)
        {
            return source;
        }
        var weaponOwner = attack.sourceWeapon?.owner;
        if (weaponOwner != null)
        {
            return actions.CanRecord(weaponOwner) ? weaponOwner : null;
        }
        return this.EmitterOwner(attack.carrier);
    }

    internal Hero? BulletOwner(Bullet bullet)
    {
        var attack = bullet.atk;
        return attack != null && (attack.source != null || attack.sourceWeapon != null)
            ? this.AttackOwner(attack) : this.EmitterOwner(bullet);
    }

    internal void RunAs(Hero? owner, Action execute, HeroAttack? action = null)
    {
        var generation = actions.Generation;
        var previous = this.Owner;
        var previousAction = this.Current;
        this.Owner = owner != null && actions.CanRecord(owner) ? owner : null;
        this.Current = this.Owner != null ? action ?? previousAction : null;
        try
        {
            execute();
        }
        finally
        {
            var stillCurrent = generation == actions.Generation;
            this.Owner = stillCurrent ? previous : null;
            this.Current = stillCurrent ? previousAction : null;
            var attackEnded = stillCurrent && previous == null;
            if (attackEnded)
            {
                EventSystem.BroadcastEvent<IOnHeroAttackEnded, IOnHeroAttackEnded.Attack>(new(this, owner));
            }
        }
    }
}
