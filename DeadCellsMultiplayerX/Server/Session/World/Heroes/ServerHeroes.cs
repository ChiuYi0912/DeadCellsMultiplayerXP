namespace DeadCellsMultiplayerX.Server.Session.World.Heroes;

using dc;
using dc.en;
using dc.tool.atk;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Heroes;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using DeadCellsMultiplayerX.Server.Session.World.Heroes.Commands;
using DeadCellsMultiplayerX.Server.Session.World.Heroes.Combat;
using DeadCellsMultiplayerX.Server.Session.World.Heroes.Replication;
using DeadCellsMultiplayerX.Server.Session.World.Mobs.Combat;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Frames;

internal sealed class ServerHeroes : Disposable
{
    private readonly MobTargeting aggro;
    private readonly ClientFrameCollector frames;
    private readonly SpawnSynchronizer spawns;
    private readonly HeroCommandExecution execution;
    private readonly ServerHeroCombat combat;
    private readonly HookGroup hooks = new();

    internal ServerHeroRoster Roster { get; }
    internal ServerHeroCombatVisuals Visuals { get; }
    internal HeroEventOutbox Events { get; }
    internal HeroCommandQueue Commands { get; }

    internal ServerHeroes(ServerHeroRoster heroes, ServerWorld world, Func<long> getTime)
    {
        this.Roster = heroes;
        this.aggro = world.Mobs.Targeting;
        this.frames = world.ClientFrames;
        this.Events = new(world.Epoch);
        this.Commands = new(heroes, this.frames);
        this.Visuals = new(world.Entities, this.frames);
        this.spawns = new(this.frames);
        this.combat = new(getTime, this.aggro, this.Events);
        this.execution = new(this.Events, heroes, this.spawns, this.combat, world, getTime);
        this.hooks.Subscribe(
            () => Hook__AttackUtils.hit += this.Hook__AttackUtils_hit,
            () => Hook__AttackUtils.hit -= this.Hook__AttackUtils_hit
        );
        this.hooks.Subscribe(
            () => Hook_Hero.applyAttackResult += this.Hook_Hero_applyAttackResult,
            () => Hook_Hero.applyAttackResult -= this.Hook_Hero_applyAttackResult
        );
        this.hooks.Subscribe(
            () => Hook_Hero.onDamage += this.Hook_Hero_onDamage,
            () => Hook_Hero.onDamage -= this.Hook_Hero_onDamage
        );
        HeroInventory.ObserveReplicas(this.hooks, hero => heroes.TryGet(hero, out _));

        this.ObserveNativeHeroes(this.hooks);
        this.frames.HeroFrameDelivered += this.OnHeroFrameDelivered;
    }

    private bool? GetMobTargetability(Entity entity, Mob? mob = null)
    {
        if (!this.Roster.TryGet(entity, out var hero))
        {
            return null;
        }

        return mob == null ? hero.CanBeMobTarget : ServerMobThreat.IsValidTarget(mob, hero);
    }

    private void OnHeroFrameDelivered(string guid, HeroUpload upload, long nowMs)
    {
        var state = upload.Dynamic;
        if (upload.VisualEffects is not { Count: > 0 and <= HeroVisualEffectData.MaxEffectsPerUpload } effects)
        {
            return;
        }

        var invalidVisualSource = this.IsDisposed || this.Events.Epoch != this.frames.Epoch
            || !this.Roster.TryGet(guid, out _)
            || string.IsNullOrEmpty(state.LevelId) || state.LevelId.Length > 128 || state.SubLevelIndex < 0
            || state.HeroGeneration < 0;
        if (invalidVisualSource)
        {
            return;
        }

        foreach (var sample in effects)
        {
            if (sample != null)
            {
                var validEffect = sample.TimeMs > 0 && sample.TimeMs >= nowMs - HeroVisualEffectData.MaxAgeMs
                && sample.TimeMs <= nowMs + 200 && sample.Effect?.IsValid() == true;
                if (validEffect)
                {
                    this.Events.RecordVisualEffect(guid, sample, state);
                }
            }
        }
    }

    private void RunNativeHit(Hook__AttackUtils.orig_hit orig, AttackData attack, Entity target)
    {
        if (attack.source is Hero hero && this.Roster.TryGet(hero, out _))
        {
            using var context = HeroContextScope.Enter(hero._level?.game, hero);
            orig(attack, target);
            return;
        }
        orig(attack, target);
    }

    public void DumpCommandJournal(TextWriter writer, int count) => this.execution.Journal.Dump(writer, count);

    internal void Tick(long nowMs)
    {
        this.Roster.Sync(this.frames, nowMs);
        this.combat.Tick(nowMs);
        this.Commands.Drain(this.execution);
        this.execution.SettleMobKills(this.frames.Epoch, nowMs);
    }

    protected override void MyDispose()
    {
        this.frames.HeroFrameDelivered -= this.OnHeroFrameDelivered;
        this.Commands.Dispose();
        this.Visuals.Dispose();
        this.Roster.Dispose();
        this.combat.Dispose();
        this.hooks.Dispose();
        this.execution.Dispose();
    }

    internal void SyncEquipment()
    {
        if (!this.IsDisposed)
        {
            this.spawns.SyncAll(this.Roster.Heroes);
        }
    }

    internal Dictionary<string, long> SnapshotMobDamageCommands()
        => this.Roster.Heroes.Where(static actor => actor.LastMobDamageCommand > 0)
            .ToDictionary(static actor => actor.OwnerGuid, static actor => actor.LastMobDamageCommand, StringComparer.Ordinal);

    private void ObserveNativeHeroes(HookGroup group)
    {
        group.Subscribe(
            () => Hook_Hero.fixedUpdate += this.UpdateHero,
            () => Hook_Hero.fixedUpdate -= this.UpdateHero);
        group.Subscribe(
            () => Hook_Hero.canBeHitBy += this.CanBeHitBy,
            () => Hook_Hero.canBeHitBy -= this.CanBeHitBy);
        group.Subscribe(
            () => Hook_Entity.canBeDetected += this.CanBeDetected,
            () => Hook_Entity.canBeDetected -= this.CanBeDetected);
    }

    private void UpdateHero(Hook_Hero.orig_fixedUpdate orig, Hero self)
    {
        if (this.Roster.TryGet(self, out _))
        {
            this.aggro.RunAsHero(self, () => orig(self));
        }
        else
        {
            orig(self);
        }
    }

    private bool CanBeHitBy(Hook_Hero.orig_canBeHitBy orig, Hero self, Entity by)
        => this.GetMobTargetability(self, by as Mob) ?? orig(self, by);

    private bool CanBeDetected(Hook_Entity.orig_canBeDetected orig, Entity self)
        => this.GetMobTargetability(self) ?? orig(self);

    private void Hook__AttackUtils_hit(Hook__AttackUtils.orig_hit orig, AttackData attack, Entity target)
    {
        if (target is not Hero)
        {
            this.RunNativeHit(orig, attack, target);
        }
    }

    private void Hook_Hero_applyAttackResult(Hook_Hero.orig_applyAttackResult orig, Hero target, AttackData attack) { }

    private void Hook_Hero_onDamage(Hook_Hero.orig_onDamage orig, Hero target, AttackData attack) { }
}
