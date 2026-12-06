namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

using System.Runtime.CompilerServices;
using dc;
using dc.en;
using dc.tool.atk;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using HaxeProxy.Runtime;

internal sealed partial class LocalHeroActionRecorder
{
    private readonly ConditionalWeakTable<Entity, ParticleEmitter> particleEmitters = [];
    private bool capturingBloodParticles;

    private sealed record ParticleEmitter(Hero Owner, int Generation, KillAction? Action);

    private void RegisterParticleEffectHooks(HookGroup group)
    {
        group.Subscribe(() => Hook_Bullet.fixedUpdate += this.Hook_Bullet_fixedUpdate,
            () => Hook_Bullet.fixedUpdate -= this.Hook_Bullet_fixedUpdate);
        group.Subscribe(() => Hook_Bullet.postUpdate += this.Hook_Bullet_postUpdate,
            () => Hook_Bullet.postUpdate -= this.Hook_Bullet_postUpdate);
        group.Subscribe(() => Hook_Grenade.fixedUpdate += this.Hook_Grenade_fixedUpdate,
            () => Hook_Grenade.fixedUpdate -= this.Hook_Grenade_fixedUpdate);
        group.Subscribe(() => Hook_Grenade.postUpdate += this.Hook_Grenade_postUpdate,
            () => Hook_Grenade.postUpdate -= this.Hook_Grenade_postUpdate);
        group.Subscribe(() => Hook_Active.fixedUpdate += this.Hook_Active_fixedUpdate,
            () => Hook_Active.fixedUpdate -= this.Hook_Active_fixedUpdate);
        group.Subscribe(() => Hook_Power.update += this.Hook_Power_update,
            () => Hook_Power.update -= this.Hook_Power_update);
        group.Subscribe(() => Hook_Fx.hitLines += this.Hook_Fx_hitLines,
            () => Hook_Fx.hitLines -= this.Hook_Fx_hitLines);
        group.Subscribe(() => Hook_Fx.bulletHit += this.Hook_Fx_bulletHit,
            () => Hook_Fx.bulletHit -= this.Hook_Fx_bulletHit);
        group.Subscribe(() => Hook_Fx.bulletHitWall += this.Hook_Fx_bulletHitWall,
            () => Hook_Fx.bulletHitWall -= this.Hook_Fx_bulletHitWall);
        group.Subscribe(() => Hook_Fx.bloodHit += this.Hook_Fx_bloodHit,
            () => Hook_Fx.bloodHit -= this.Hook_Fx_bloodHit);
        group.Subscribe(() => Hook_Fx.bloodHitFree += this.Hook_Fx_bloodHitFree,
            () => Hook_Fx.bloodHitFree -= this.Hook_Fx_bloodHitFree);
        group.Subscribe(() => Hook_Fx.shoot += this.Hook_Fx_shoot,
            () => Hook_Fx.shoot -= this.Hook_Fx_shoot);
        group.Subscribe(() => Hook_Fx.fireSparks += this.Hook_Fx_fireSparks,
            () => Hook_Fx.fireSparks -= this.Hook_Fx_fireSparks);
        group.Subscribe(() => Hook_Fx.electricHit += this.Hook_Fx_electricHit,
            () => Hook_Fx.electricHit -= this.Hook_Fx_electricHit);
        group.Subscribe(() => Hook_Fx.whipHit += this.Hook_Fx_whipHit,
            () => Hook_Fx.whipHit -= this.Hook_Fx_whipHit);
        group.Subscribe(() => Hook_Fx.sparkBomb += this.Hook_Fx_sparkBomb,
            () => Hook_Fx.sparkBomb -= this.Hook_Fx_sparkBomb);
        group.Subscribe(() => Hook_Fx.radiusExplosion += this.Hook_Fx_radiusExplosion,
            () => Hook_Fx.radiusExplosion -= this.Hook_Fx_radiusExplosion);
        group.Subscribe(() => Hook_Fx.dotsExplosion += this.Hook_Fx_dotsExplosion,
            () => Hook_Fx.dotsExplosion -= this.Hook_Fx_dotsExplosion);
        group.Subscribe(() => Hook_Fx.frostExplosion += this.Hook_Fx_frostExplosion,
            () => Hook_Fx.frostExplosion -= this.Hook_Fx_frostExplosion);
        group.Subscribe(() => Hook_Fx.tailLine += this.Hook_Fx_tailLine,
            () => Hook_Fx.tailLine -= this.Hook_Fx_tailLine);
        group.Subscribe(() => Hook_Fx.tailLineFree += this.Hook_Fx_tailLineFree,
            () => Hook_Fx.tailLineFree -= this.Hook_Fx_tailLineFree);
    }

    private void TrackWeaponEffectEmitter(Entity entity)
    {
        if (this.weaponEffectOwner is { } hero && entity is Bullet or Grenade or AnathemaProjectile or Active)
        {
            this.particleEmitters.AddOrUpdate(entity, new ParticleEmitter(hero, this.generation, this.activeKillAction));
            this.TrackCombatVisual(entity);
        }
    }

    private Hero? FindParticleEmitterOwner(Entity? entity)
        => entity != null && this.particleEmitters.TryGetValue(entity, out var emitter)
            && emitter.Generation == this.generation && this.CanRecord(emitter.Owner) ? emitter.Owner : null;

    private Hero? FindParticleAttackOwner(AttackData attack)
    {
        if (attack.source is Hero hero)
        {
            return this.CanRecord(hero) ? hero : null;
        }
        if (attack.source is Mob)
        {
            return null;
        }

        var source = this.FindParticleEmitterOwner(attack.source);
        if (source != null)
        {
            return source;
        }
        if (attack.sourceWeapon?.owner is { } weaponOwner)
        {
            return this.CanRecord(weaponOwner) ? weaponOwner : null;
        }
        return this.FindParticleEmitterOwner(attack.carrier);
    }

    private Hero? FindBulletParticleOwner(Bullet bullet)
        => bullet.atk is { } attack && (attack.source != null || attack.sourceWeapon != null)
            ? this.FindParticleAttackOwner(attack) : this.FindParticleEmitterOwner(bullet);

    private void Hook_Bullet_fixedUpdate(Hook_Bullet.orig_fixedUpdate orig, Bullet self)
    {
        var owner = this.FindBulletParticleOwner(self);
        if (owner != null)
        {
            this.WithWeaponEffectOwner(owner, () => orig(self), this.FindEmitterKillAction(self));
            return;
        }
        orig(self);
    }

    private void Hook_Bullet_postUpdate(Hook_Bullet.orig_postUpdate orig, Bullet self)
    {
        var owner = this.FindBulletParticleOwner(self);
        if (owner != null)
        {
            if (!self.destroyed)
            {
                this.TrackCombatVisual(self);
            }
            this.WithWeaponEffectOwner(owner, () => orig(self), this.FindEmitterKillAction(self));
            return;
        }
        orig(self);
    }

    private void Hook_Grenade_fixedUpdate(Hook_Grenade.orig_fixedUpdate orig, Grenade self)
    {
        var owner = this.FindParticleEmitterOwner(self);
        if (owner != null)
        {
            this.WithWeaponEffectOwner(owner, () => orig(self), this.FindEmitterKillAction(self));
            return;
        }
        orig(self);
    }

    private void Hook_Grenade_postUpdate(Hook_Grenade.orig_postUpdate orig, Grenade self)
    {
        var owner = this.FindParticleEmitterOwner(self);
        if (owner != null)
        {
            this.WithWeaponEffectOwner(owner, () => orig(self), this.FindEmitterKillAction(self));
            return;
        }
        orig(self);
    }

    private void Hook_Active_fixedUpdate(Hook_Active.orig_fixedUpdate orig, Active self)
    {
        var owner = this.FindParticleEmitterOwner(self);
        if (owner != null)
        {
            this.WithWeaponEffectOwner(owner, () => orig(self), this.FindEmitterKillAction(self));
            return;
        }
        orig(self);
    }

    private void Hook_Power_update(Hook_Power.orig_update orig, Power self)
    {
        var owner = self?.owner as Hero;
        if (owner != null && this.CanRecord(owner))
        {
            this.WithWeaponEffectOwner(owner, () => orig(self));
            return;
        }
        orig(self);
    }

    private void Hook_Fx_hitLines(Hook_Fx.orig_hitLines orig, Fx self, double x, double y, int dir,
        int color, bool? onTop, Ref<int> sparkCount, Ref<int> deflectCount)
    {
        orig(self, x, y, dir, color, onTop, sparkCount, deflectCount);
        if (this.weaponEffectOwner is { } hero)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.HitLines, x, y,
                Color: color, Direction: dir, OnTop: onTop, SparkCount: sparkCount.IsNull ? null : sparkCount.Value,
                DeflectCount: deflectCount.IsNull ? null : deflectCount.Value));
        }
    }

    private void Hook_Fx_bulletHit(Hook_Fx.orig_bulletHit orig, Fx self, double x, double y, double angle,
        int color, double? lightIntensity)
    {
        orig(self, x, y, angle, color, lightIntensity);
        if (this.weaponEffectOwner is { } hero)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.BulletHit, x, y,
                Color: color, Angle: angle, LightIntensity: lightIntensity));
        }
    }

    private void Hook_Fx_bloodHit(Hook_Fx.orig_bloodHit orig, Fx self, AttackData attack, Entity target)
    {
        var owner = this.FindParticleAttackOwner(attack);
        if (owner == null)
        {
            orig(self, attack, target);
            return;
        }

        this.WithWeaponEffectOwner(owner, () => this.CaptureBloodParticles(() => orig(self, attack, target)));
    }

    private void Hook_Fx_bloodHitFree(Hook_Fx.orig_bloodHitFree orig, Fx self, double x, double y, int dir)
    {
        if (this.weaponEffectOwner == null)
        {
            orig(self, x, y, dir);
            return;
        }

        this.CaptureBloodParticles(() => orig(self, x, y, dir));
    }

    private void CaptureBloodParticles(Action execute)
    {
        var wasCapturing = this.capturingBloodParticles;
        this.capturingBloodParticles = true;
        try
        {
            execute();
        }
        finally
        {
            this.capturingBloodParticles = wasCapturing;
        }
    }

    private void Hook_Fx_bulletHitWall(Hook_Fx.orig_bulletHitWall orig, Fx self, double x, double y, int color)
    {
        orig(self, x, y, color);
        if (this.weaponEffectOwner is { } hero)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.BulletHitWall, x, y,
                Color: color));
        }
    }

    private void Hook_Fx_shoot(Hook_Fx.orig_shoot orig, Fx self, double x, double y, double angle, int color)
    {
        orig(self, x, y, angle, color);
        if (this.weaponEffectOwner is { } hero)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.Shoot, x, y,
                Color: color, Angle: angle));
        }
    }

    private void Hook_Fx_fireSparks(Hook_Fx.orig_fireSparks orig, Fx self, double x, double y, Ref<bool> top)
    {
        orig(self, x, y, top);
        if (this.weaponEffectOwner is { } hero)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.FireSparks, x, y,
                OnTop: top.IsNull ? null : top.Value));
        }
    }

    private void Hook_Fx_electricHit(Hook_Fx.orig_electricHit orig, Fx self, double x, double y, int color)
    {
        orig(self, x, y, color);
        if (this.weaponEffectOwner is { } hero)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.ElectricHit, x, y,
                Color: color));
        }
    }

    private void Hook_Fx_whipHit(Hook_Fx.orig_whipHit orig, Fx self, double x, double y, int color)
    {
        orig(self, x, y, color);
        if (this.weaponEffectOwner is { } hero)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.WhipHit, x, y,
                Color: color));
        }
    }

    private void Hook_Fx_sparkBomb(Hook_Fx.orig_sparkBomb orig, Fx self, double x, double y, int color)
    {
        orig(self, x, y, color);
        if (this.weaponEffectOwner is { } hero)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.SparkBomb, x, y,
                Color: color));
        }
    }

    private void Hook_Fx_radiusExplosion(Hook_Fx.orig_radiusExplosion orig, Fx self, double x, double y, double radius, int color, Ref<double> duration)
    {
        orig(self, x, y, radius, color, duration);
        if (this.weaponEffectOwner is { } hero)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.RadiusExplosion, x, y,
                Color: color, Radius: radius, Duration: duration.IsNull ? null : duration.Value));
        }
    }

    private void Hook_Fx_dotsExplosion(Hook_Fx.orig_dotsExplosion orig, Fx self, double x, double y, double radius, int color)
    {
        orig(self, x, y, radius, color);
        if (this.weaponEffectOwner is { } hero)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.DotsExplosion, x, y,
                Color: color, Radius: radius));
        }
    }

    private void Hook_Fx_frostExplosion(Hook_Fx.orig_frostExplosion orig, Fx self, double x, double y, int dir, double range, int color)
    {
        orig(self, x, y, dir, range, color);
        if (this.weaponEffectOwner is { } hero)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.FrostExplosion, x, y,
                Color: color, Direction: dir, Radius: range));
        }
    }

    private void Hook_Fx_tailLine(Hook_Fx.orig_tailLine orig, Fx self, Entity emitter, int color,
        double alpha, double thickness, double? duration, Ref<double> offX, Ref<double> offY)
    {
        var owner = emitter is Hero hero && ReferenceEquals(hero, this.weaponEffectOwner) ? hero
            : emitter is Bullet bullet ? this.FindBulletParticleOwner(bullet) : this.FindParticleEmitterOwner(emitter);
        if (owner == null || emitter.lastTail is not { } previous)
        {
            orig(self, emitter, color, alpha, thickness, duration, offX, offY);
            return;
        }

        var startX = previous.tailX;
        var startY = previous.tailY;
        var startTime = previous.tailTime;
        orig(self, emitter, color, alpha, thickness, duration, offX, offY);
        var current = emitter.lastTail;
        if (current == null || current.tailTime - startTime is not (> 0 and < 0.1))
        {
            return;
        }

        // Native tailLine places the segment at the previous endpoint and subtracts half the entity's height.
        var halfHeight = emitter.hei * 0.5;
        this.RecordParticleEffect(owner, self, new HeroParticleEffect(HeroParticleEffectKind.TailLine,
            current.tailX, current.tailY - halfHeight, Color: color, Duration: duration,
            Trail: new HeroParticleTrail(startX, startY - halfHeight, alpha, thickness)));
    }

    private void Hook_Fx_tailLineFree(Hook_Fx.orig_tailLineFree orig, Fx self, double x1, double y1,
        double x2, double y2, int color, double alpha, double thickness, double? duration)
    {
        orig(self, x1, y1, x2, y2, color, alpha, thickness, duration);
        if (this.weaponEffectOwner is { } hero)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.TailLine,
                x1, y1, Color: color, Duration: duration, Trail: new HeroParticleTrail(x2, y2, alpha, thickness)));
        }
    }

    private void RecordParticleEffect(Hero hero, Fx fx, HeroParticleEffect particle)
    {
        if (this.CanRecordVisualEffect(hero, fx))
        {
            this.session.RecordHeroVisualEffect(hero, new HeroVisualEffectData(HeroVisualEffectKind.Particle, Particle: particle));
        }
    }
}
