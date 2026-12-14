namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

using dc;
using dc.en;
using dc.tool.atk;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine;
using HaxeProxy.Runtime;
using ModCore.Events;

internal sealed class HeroParticleEffects(
    LocalHeroActionRecorder actions, HeroAttackOrigins origins)
{
    internal bool CapturingBlood => this.capturingBloodParticles;
    internal bool CapturingComposite => this.capturingCompositeParticle;
    private bool capturingBloodParticles;
    private bool capturingCompositeParticle;

    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(() => Hook_Fx.hitLines += this.Hook_Fx_hitLines,
            () => Hook_Fx.hitLines -= this.Hook_Fx_hitLines);
        group.Subscribe(() => Hook_Fx.bulletHit += this.Hook_Fx_bulletHit,
            () => Hook_Fx.bulletHit -= this.Hook_Fx_bulletHit);
        group.Subscribe(() => Hook_Fx.bulletHitWall += this.Hook_Fx_bulletHitWall,
            () => Hook_Fx.bulletHitWall -= this.Hook_Fx_bulletHitWall);
        group.Subscribe(() => Hook_Fx.bulletVanish += this.Hook_Fx_bulletVanish,
            () => Hook_Fx.bulletVanish -= this.Hook_Fx_bulletVanish);
        group.Subscribe(() => Hook_Fx.groundStones += this.Hook_Fx_groundStones,
            () => Hook_Fx.groundStones -= this.Hook_Fx_groundStones);
        group.Subscribe(() => Hook_Fx.solidExplosion += this.Hook_Fx_solidExplosion,
            () => Hook_Fx.solidExplosion -= this.Hook_Fx_solidExplosion);
        group.Subscribe(() => Hook_Fx.dirtExplosion += this.Hook_Fx_dirtExplosion,
            () => Hook_Fx.dirtExplosion -= this.Hook_Fx_dirtExplosion);
        group.Subscribe(() => Hook_Fx.deflagration += this.Hook_Fx_deflagration,
            () => Hook_Fx.deflagration -= this.Hook_Fx_deflagration);
        group.Subscribe(() => Hook_Fx.lightningBoltWhip += this.Hook_Fx_lightningBoltWhip,
            () => Hook_Fx.lightningBoltWhip -= this.Hook_Fx_lightningBoltWhip);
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

    internal bool CanRecordVisualEffect(Hero? hero, Fx fx)
        => !this.capturingCompositeParticle && hero != null && actions.CanRecord(hero) && actions.CanUploadEffects
            && hero._level?.fx?.HashlinkPointer == fx.HashlinkPointer;

    private void Hook_Fx_hitLines(Hook_Fx.orig_hitLines orig, Fx self, double x, double y, int dir,
        int color, bool? onTop, Ref<int> sparkCount, Ref<int> deflectCount)
    {
        orig(self, x, y, dir, color, onTop, sparkCount, deflectCount);
        var hero = origins.Owner;
        if (hero != null)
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
        var hero = origins.Owner;
        if (hero != null)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.BulletHit, x, y,
                Color: color, Angle: angle, LightIntensity: lightIntensity));
        }
    }

    private void Hook_Fx_bloodHit(Hook_Fx.orig_bloodHit orig, Fx self, AttackData attack, Entity target)
    {
        var owner = origins.AttackOwner(attack);
        var ownerIsMissing = owner == null;
        if (ownerIsMissing)
        {
            orig(self, attack, target);
            return;
        }

        origins.RunAs(owner, () => this.CaptureBloodParticles(() => orig(self, attack, target)));
    }

    private void Hook_Fx_bloodHitFree(Hook_Fx.orig_bloodHitFree orig, Fx self, double x, double y, int dir)
    {
        var ownerIsMissingNow = origins.Owner == null;
        if (ownerIsMissingNow)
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
        var hero = origins.Owner;
        if (hero != null)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.BulletHitWall, x, y,
                Color: color));
        }
    }

    private void Hook_Fx_shoot(Hook_Fx.orig_shoot orig, Fx self, double x, double y, double angle, int color)
    {
        orig(self, x, y, angle, color);
        var hero = origins.Owner;
        if (hero != null)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.Shoot, x, y,
                Color: color, Angle: angle));
        }
    }

    private void Hook_Fx_fireSparks(Hook_Fx.orig_fireSparks orig, Fx self, double x, double y, Ref<bool> top)
    {
        orig(self, x, y, top);
        var hero = origins.Owner;
        if (hero != null)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.FireSparks, x, y,
                OnTop: top.IsNull ? null : top.Value));
        }
    }

    private void Hook_Fx_electricHit(Hook_Fx.orig_electricHit orig, Fx self, double x, double y, int color)
    {
        orig(self, x, y, color);
        var hero = origins.Owner;
        if (hero != null)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.ElectricHit, x, y,
                Color: color));
        }
    }

    private void Hook_Fx_whipHit(Hook_Fx.orig_whipHit orig, Fx self, double x, double y, int color)
    {
        orig(self, x, y, color);
        var hero = origins.Owner;
        if (hero != null)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.WhipHit, x, y,
                Color: color));
        }
    }

    private void Hook_Fx_sparkBomb(Hook_Fx.orig_sparkBomb orig, Fx self, double x, double y, int color)
    {
        orig(self, x, y, color);
        var hero = origins.Owner;
        if (hero != null)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.SparkBomb, x, y,
                Color: color));
        }
    }

    private void Hook_Fx_radiusExplosion(Hook_Fx.orig_radiusExplosion orig, Fx self, double x, double y, double radius, int color, Ref<double> duration)
    {
        orig(self, x, y, radius, color, duration);
        var hero = origins.Owner;
        if (hero != null)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.RadiusExplosion, x, y,
                Color: color, Radius: radius, Duration: duration.IsNull ? null : duration.Value));
        }
    }

    private void Hook_Fx_dotsExplosion(Hook_Fx.orig_dotsExplosion orig, Fx self, double x, double y, double radius, int color)
    {
        orig(self, x, y, radius, color);
        var hero = origins.Owner;
        if (hero != null)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.DotsExplosion, x, y,
                Color: color, Radius: radius));
        }
    }

    private void Hook_Fx_frostExplosion(Hook_Fx.orig_frostExplosion orig, Fx self, double x, double y, int dir, double range, int color)
    {
        orig(self, x, y, dir, range, color);
        var hero = origins.Owner;
        if (hero != null)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.FrostExplosion, x, y,
                Color: color, Direction: dir, Radius: range));
        }
    }

    private void Hook_Fx_bulletVanish(Hook_Fx.orig_bulletVanish orig, Fx self, double x, double y, double angle, int color)
        => this.CaptureCompositeParticle(self, new(HeroParticleEffectKind.BulletVanish, x, y, Color: color, Angle: angle),
            () => orig(self, x, y, angle, color));

    private void Hook_Fx_groundStones(Hook_Fx.orig_groundStones orig, Fx self, double x, double y, int? color, double? power)
        => this.CaptureCompositeParticle(self, new(HeroParticleEffectKind.GroundStones, x, y, Color: color, Scale: power),
            () => orig(self, x, y, color, power));

    private void Hook_Fx_solidExplosion(Hook_Fx.orig_solidExplosion orig, Fx self, double x, double y, int color, int outer,
        Ref<double> radiusScale, Ref<double> alpha)
    {
        var effect = new HeroParticleEffect(HeroParticleEffectKind.SolidExplosion, x, y, Color: color,
            SecondaryColor: outer, Scale: radiusScale.IsNull ? null : radiusScale.Value, Alpha: alpha.IsNull ? null : alpha.Value);
        var capture = this.BeginCompositeParticle(self, effect);
        using (capture)
        {
            orig(self, x, y, color, outer, radiusScale, alpha);
        }
        this.RecordCompositeParticle(capture.Owner, self, effect);
    }

    private void Hook_Fx_dirtExplosion(Hook_Fx.orig_dirtExplosion orig, Fx self, double x, double y, double radius,
        int firstColor, int secondColor, Ref<bool> top)
    {
        var effect = new HeroParticleEffect(HeroParticleEffectKind.DirtExplosion, x, y, Color: firstColor,
            Radius: radius, SecondaryColor: secondColor, OnTop: top.IsNull ? null : top.Value);
        var capture = this.BeginCompositeParticle(self, effect);
        using (capture)
        {
            orig(self, x, y, radius, firstColor, secondColor, top);
        }
        this.RecordCompositeParticle(capture.Owner, self, effect);
    }

    private void Hook_Fx_deflagration(Hook_Fx.orig_deflagration orig, Fx self, double x, double y, double radius,
        int core, int outer, Ref<bool> skipDots, Ref<double> intensity)
    {
        var effect = new HeroParticleEffect(HeroParticleEffectKind.Deflagration, x, y, Color: core,
            Radius: radius, SecondaryColor: outer, SkipDots: skipDots.IsNull ? null : skipDots.Value,
            Scale: intensity.IsNull ? null : intensity.Value);
        var capture = this.BeginCompositeParticle(self, effect);
        using (capture)
        {
            orig(self, x, y, radius, core, outer, skipDots, intensity);
        }
        this.RecordCompositeParticle(capture.Owner, self, effect);
    }

    private void Hook_Fx_lightningBoltWhip(Hook_Fx.orig_lightningBoltWhip orig, Fx self, double fromX, double fromY,
        double toX, double toY, double curveDistance, int color, int coreColor, bool hit)
        => this.CaptureCompositeParticle(self, new(HeroParticleEffectKind.LightningBoltWhip, fromX, fromY,
            Color: color, SecondaryColor: coreColor, Arc: new(toX, toY, curveDistance, hit)),
            () => orig(self, fromX, fromY, toX, toY, curveDistance, color, coreColor, hit));

    private void CaptureCompositeParticle(Fx fx, HeroParticleEffect effect, Action execute)
    {
        var capture = this.BeginCompositeParticle(fx, effect);
        using (capture)
        {
            execute();
        }
        this.RecordCompositeParticle(capture.Owner, fx, effect);
    }

    private CompositeParticleScope BeginCompositeParticle(Fx fx, HeroParticleEffect effect)
    {
        // The matching native playback emits the constituent particles and clips itself.
        var owner = origins.Owner;
        var cannotRecordVisualEffectOrNotEffectIsValid = !this.CanRecordVisualEffect(owner, fx) || !effect.IsValid();
        if (cannotRecordVisualEffectOrNotEffectIsValid)
        {
            return default;
        }
        this.capturingCompositeParticle = true;
        return new(this, owner);
    }

    private void RecordCompositeParticle(Hero? hero, Fx fx, HeroParticleEffect effect)
    {
        if (hero != null)
        {
            this.RecordParticleEffect(hero, fx, effect);
        }
    }

    private readonly struct CompositeParticleScope(HeroParticleEffects? recorder, Hero? owner) : IDisposable
    {
        public Hero? Owner => owner;

        public void Dispose()
        {
            if (recorder != null)
            {
                recorder.capturingCompositeParticle = false;
            }
        }
    }

    private void Hook_Fx_tailLine(Hook_Fx.orig_tailLine orig, Fx self, Entity emitter, int color,
        double alpha, double thickness, double? duration, Ref<double> offX, Ref<double> offY)
    {
        var owner = emitter is Hero hero && ReferenceEquals(hero, origins.Owner) ? hero
            : emitter is Bullet bullet ? origins.BulletOwner(bullet) : origins.EmitterOwner(emitter);
        var previous = owner == null ? null : emitter.lastTail;
        if (owner == null || previous == null)
        {
            orig(self, emitter, color, alpha, thickness, duration, offX, offY);
            return;
        }

        var startX = previous.tailX;
        var startY = previous.tailY;
        var startTime = previous.tailTime;
        orig(self, emitter, color, alpha, thickness, duration, offX, offY);
        var current = emitter.lastTail;
        if (current == null)
        {
            return;
        }

        var tailTimeDifferenceMatchesRange = current.tailTime - startTime is not (> 0 and < 0.1);
        if (tailTimeDifferenceMatchesRange)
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
        var hero = origins.Owner;
        if (hero != null)
        {
            this.RecordParticleEffect(hero, self, new HeroParticleEffect(HeroParticleEffectKind.TailLine,
                x1, y1, Color: color, Duration: duration, Trail: new HeroParticleTrail(x2, y2, alpha, thickness)));
        }
    }

    internal void RecordParticleEffect(Hero hero, Fx fx, HeroParticleEffect particle)
    {
        if (this.CanRecordVisualEffect(hero, fx))
        {
            EventSystem.BroadcastEvent<IOnHeroVisualEffect, IOnHeroVisualEffect.Sample>(
                new(actions, hero, new HeroVisualEffectData(HeroVisualEffectKind.Particle, Particle: particle)));
        }
    }
}
