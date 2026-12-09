namespace DeadCellsMultiplayerX.Server.World.Heroes;

using dc;
using dc.en;
using dc.tool.atk;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Hooks.Heroes;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Networking.HeroMessages;
using DeadCellsMultiplayerX.Server.World.Actors;
using DeadCellsMultiplayerX.Server.World.Heroes.Actions;
using DeadCellsMultiplayerX.Server.World.Heroes.Combat;
using DeadCellsMultiplayerX.Server.World.Heroes.Hooks;
using DeadCellsMultiplayerX.Server.World.Heroes.Replication;
using DeadCellsMultiplayerX.Server.World.Items;
using DeadCellsMultiplayerX.Server.World.Doors;
using DeadCellsMultiplayerX.Server.World.Loot;
using DeadCellsMultiplayerX.Server.World.Mobs;
using DeadCellsMultiplayerX.Server.World.Mobs.Combat;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using DeadCellsMultiplayerX.Server.World.Replication.Frames;

/// <summary>
/// 在游戏线程维护服务端 Hero、装备状态和已经收件的动作命令。
/// </summary>
internal sealed class ServerHeroComponent : ServerActorComponent, IServerHeroFrameSource, IServerHeroHookHost
{
    private readonly ServerHeroManager heroes;
    private readonly ServerAggroManager aggro;
    private readonly ClientFrameCollector frames;
    private readonly ServerActorState actorState = new();
    private readonly SpawnSynchronizer spawns;
    private readonly ServerHeroMessages messages;
    private readonly ServerHeroCombat combat;
    private readonly HookGroup hooks = new();
    private readonly Queue<(string Guid, HeroCommandMessage[] Commands, long? LoadoutFrame, TaskCompletionSource<bool> Completion)> pending = [];

    public ServerHeroComponent(ServerHeroManager heroes, ClientFrameCollector frames, ServerEntityRegistry entities,
        Func<long> getTime, ServerAggroManager aggro, ServerLootRuntime loot, ServerItemDropHandler itemDrops, ServerDoorEntityHandler doors,
        Func<ServerHero, MobAttackResultData, bool> reportMobAttack, ServerMobInfectionRespawner infectionRespawner)
    {
        this.heroes = heroes;
        this.aggro = aggro;
        this.frames = frames;
        this.spawns = new SpawnSynchronizer(frames);
        this.combat = new ServerHeroCombat(getTime, aggro);
        this.messages = new ServerHeroMessages(this.actorState, heroes, this.spawns,
            frames, this.combat, new ServerMobKillReports(entities, infectionRespawner, aggro),
            reportMobAttack, getTime, loot, itemDrops, doors);
        this.combat.RegisterHooks(this.hooks);
        new HeroAttackHooks(static target => target is not Hero, this.RunNativeHit).RegisterHooks(this.hooks);
        new HeroReplicaHooks(hero => heroes.TryGet(hero, out _)).RegisterHooks(this.hooks);

        new ServerHeroHooks(this).RegisterHooks(this.hooks);
        this.frames.HeroFrameDelivered += this.OnHeroFrameDelivered;
    }

    bool IServerHeroHookHost.IsClientHero(Entity entity) => this.heroes.TryGet(entity, out _);

    bool? IServerHeroHookHost.GetMobTargetability(Entity entity, Mob? mob)
    {
        if (!this.heroes.TryGet(entity, out var hero))
        {
            return null;
        }

        return mob == null ? hero.CanBeMobTarget : this.aggro.IsValidTarget(mob, hero);
    }

    void IServerHeroHookHost.RunAsHero(Hero hero, Action original) => this.aggro.RunAsHero(hero, original);

    private void OnHeroFrameDelivered(string guid, HeroUpload upload, long nowMs)
    {
        var state = upload.Dynamic;
        if (upload.VisualEffects is not { Count: > 0 and <= HeroVisualEffectData.MaxEffectsPerUpload } effects
            || this.IsDisposed || this.actorState.Epoch != this.frames.Epoch
            || !this.heroes.TryGet(guid, out _)
            || string.IsNullOrEmpty(state.LevelId) || state.LevelId.Length > 128 || state.SubLevelIndex < 0
            || state.HeroGeneration < 0)
        {
            return;
        }

        foreach (var sample in effects)
        {
            if (sample != null && sample.TimeMs > 0 && sample.TimeMs >= nowMs - HeroVisualEffectData.MaxAgeMs
                && sample.TimeMs <= nowMs + 200 && sample.Effect?.IsValid() == true)
            {
                this.actorState.RecordVisualEffect(guid, sample, state);
            }
        }
    }

    private void RunNativeHit(Hook__AttackUtils.orig_hit orig, AttackData attack, Entity target)
    {
        if (attack.source is Hero hero && this.heroes.TryGet(hero, out _))
        {
            using var context = HeroContextScope.Enter(hero._level?.game, hero);
            orig(attack, target);
            return;
        }
        orig(attack, target);
    }

    public void DumpCommandJournal(TextWriter writer, int count) => this.messages.Journal.Dump(writer, count);

    protected override void OnBeginEpoch(int epoch)
    {
        this.combat.Clear();
        this.actorState.BeginEpoch(epoch);
        this.messages.BeginEpoch();
        this.Logger.Information("Client hero action epoch begin: {Epoch}", epoch);
    }

    protected override void OnTick(long nowMs)
    {
        this.heroes.Sync(this.frames, nowMs);
        this.combat.Tick(nowMs);
        var count = this.pending.Count;
        while (count-- > 0 && this.pending.TryDequeue(out var batch))
        {
            if (this.IsDisposed || !this.frames.TryGetHeroState(batch.Guid, out var current)
                || batch.Commands[^1].HeroGeneration > current.HeroGeneration
                || (batch.LoadoutFrame is long sequence && !this.frames.HasDeliveredFrame(batch.Guid, sequence)))
            {
                batch.Completion.TrySetResult(false);
                continue;
            }

            var completed = false;
            try
            {
                foreach (var command in batch.Commands)
                {
                    this.messages.Handle(batch.Guid, command);
                }
                completed = true;
            }
            finally
            {
                batch.Completion.TrySetResult(completed);
            }
        }
        this.messages.SettleMobKills(this.frames.Epoch, nowMs);
    }

    protected override void MyDispose()
    {
        this.frames.HeroFrameDelivered -= this.OnHeroFrameDelivered;
        while (this.pending.TryDequeue(out var batch))
        {
            batch.Completion.TrySetResult(false);
        }
        this.DisposeSafely(this.heroes, "client heroes");
        this.combat.Clear();
        this.hooks.Dispose();
        this.DisposeSafely(this.messages, "hero messages");
        this.actorState.Reset();
    }

    void IServerHeroFrameSource.SyncEquipment()
    {
        if (!this.IsDisposed)
        {
            this.spawns.SyncAll(this.heroes.Heroes);
        }
    }

    List<HeroEventMessage> IServerHeroFrameSource.PeekHeroEvents() => this.actorState.PeekEvents();

    Dictionary<string, long> IServerHeroFrameSource.SnapshotMobDamageCommands()
        => this.heroes.Heroes.Where(static actor => actor.LastMobDamageCommand > 0)
            .ToDictionary(static actor => actor.OwnerGuid, static actor => actor.LastMobDamageCommand, StringComparer.Ordinal);

    void IServerHeroFrameSource.CommitHeroEvents(int count) => this.actorState.CommitEvents(count);

    public Task<bool> QueueCommands(string senderGuid, HeroCommandMessage[] commands)
    {
        if (this.IsDisposed || commands == null || commands.Length is 0 or > 32 || this.pending.Count >= 64
            || !this.heroes.TryGet(senderGuid, out _))
        {
            return Task.FromResult(false);
        }

        long previous = 0;
        long? loadoutFrame = null;
        foreach (var command in commands)
        {
            if (command == null || command.CommandId <= previous || command.Epoch != this.actorState.Epoch
                || command.Payload == null || command.Payload.Length > HeroMessageCatalog.DefaultMaxPayloadBytes)
            {
                return Task.FromResult(false);
            }
            previous = command.CommandId;
            if (command.RequiredLoadoutFrame is long sequence)
            {
                if (command.TypeId != HeroMessageIds.SkillUse || loadoutFrame.HasValue || sequence < 0)
                {
                    return Task.FromResult(false);
                }
                loadoutFrame = sequence;
            }
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        this.pending.Enqueue((senderGuid, commands, loadoutFrame, completion));
        return completion.Task;
    }
}
