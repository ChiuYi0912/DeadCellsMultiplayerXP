namespace DeadCellsMultiplayerX.Server.World.Heroes;

using dc;
using dc.en;
using dc.tool.atk;
using dc.tool.weap;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Server.World.Heroes.Actions.Commands;
using DeadCellsMultiplayerX.Server.World.Heroes.Replication;
using DeadCellsMultiplayerX.Server.World.Heroes.Shield;
using DeadCellsMultiplayerX.Server.World.Items;
using DeadCellsMultiplayerX.Server.World.Loot;
using DeadCellsMultiplayerX.Server.World.Mobs.Combat;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using DeadCellsMultiplayerX.Server.World.Replication.Frames;

/// <summary>
/// 持有原生 Hero 管理器、同步、动作与格挡状态，以及自身的 Hook 租约。
/// </summary>
internal sealed class ServerHeroComponent : ServerActorComponent, IServerHeroFrameSource, IServerHeroHookHost, IServerShieldHookHost
{
    private readonly ServerHeroManager heroes;
    private readonly ServerAggroManager aggro;
    private readonly ClientFrameCollector frames;
    private readonly ServerActorState actorState = new();
    private readonly SpawnSynchronizer spawns;
    private readonly ServerHeroMessages messages;
    private readonly ShieldAttackArbiter shield;
    private readonly HookGroup hooks = new();

    public ServerHeroComponent(ServerHeroManager heroes, ClientFrameCollector frames,
        ServerEntityRegistry entities, ServerEntityHistory history, Func<long> getTime, ServerAggroManager aggro,
        ServerLootRuntime loot, ServerItemDropHandler itemDrops)
    {
        this.heroes = heroes;
        this.aggro = aggro;
        this.frames = frames;
        this.spawns = new SpawnSynchronizer(frames);
        this.shield = new ShieldAttackArbiter(this.actorState, entities, getTime);
        this.messages = new ServerHeroMessages(this.actorState, heroes, this.spawns,
            frames, entities, history, getTime, loot, itemDrops);

        this.hooks.Subscribe(() => this.frames.CommandsReceived += this.HandleCommands,
            () => this.frames.CommandsReceived -= this.HandleCommands);
        new ServerHeroHooks(this).RegisterHooks(this.hooks);
        new ServerShieldHooks(this).RegisterHooks(this.hooks);

    }

    bool IServerHeroHookHost.IsClientHero(Entity entity) => this.heroes.TryGet(entity, out _);
    void IServerHeroHookHost.RunAsHero(Hero hero, Action original) => this.aggro.RunAsHero(hero, original);

    public void OnShieldBlock(BaseShield shield, AttackData? sourceAtk, bool fullParry)
    {
        if (!this.IsDisposed && shield.owner is { } owner && this.heroes.TryGet(owner, out var hero))
        {
            this.shield.OnBlock(hero, shield, sourceAtk, fullParry);
        }
    }

    public void OnShieldCounter(BaseShield shield, AttackData? sourceAtk, bool fullParry)
    {
        if (!this.IsDisposed && shield.owner is { } owner && this.heroes.TryGet(owner, out _))
        {
            this.shield.OnCounter(shield, sourceAtk, fullParry);
        }
    }

    public void DumpCommandJournal(TextWriter writer, int count) => this.messages.Journal.Dump(writer, count);

    protected override void OnBeginEpoch(int epoch)
    {
        this.actorState.BeginEpoch(epoch);
        this.messages.BeginEpoch();
        this.shield.Clear();
        this.Logger.Information("Client hero action epoch begin: {Epoch}", epoch);
    }

    protected override void OnTick(long nowMs) => this.heroes.Sync(this.frames, nowMs);

    protected override void MyDispose()
    {
        this.DisposeSafely(this.heroes, "client heroes");
        this.hooks.Dispose();
        this.DisposeSafely(this.messages, "hero messages");
        this.actorState.Reset();
        this.shield.Clear();
    }

    void IServerHeroFrameSource.SyncEquipment()
    {
        if (!this.IsDisposed)
        {
            this.spawns.SyncAll(this.heroes.Heroes);
        }
    }

    List<HeroEventMessage> IServerHeroFrameSource.PeekHeroEvents()
    {
        this.shield.Clear();
        return this.actorState.PeekEvents();
    }

    void IServerHeroFrameSource.CommitHeroEvents(int count) => this.actorState.CommitEvents(count);

    private void HandleCommands(string senderGuid, IReadOnlyList<HeroCommandMessage> commands)
    {
        if (this.IsDisposed || commands == null)
        {
            return;
        }

        foreach (var command in commands)
        {
            this.messages.Handle(senderGuid, command);
        }
    }
}
