namespace DeadCellsMultiplayerX.Server.Session.World;

using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Server.Session.World.Mobs;
using DeadCellsMultiplayerX.Server.Session.Native.Levels;
using DeadCellsMultiplayerX.Server.Session.World.Doors;
using DeadCellsMultiplayerX.Server.Session.World.Heroes;
using DeadCellsMultiplayerX.Server.Session.World.Items;
using DeadCellsMultiplayerX.Server.Session.World.Loot;
using DeadCellsMultiplayerX.Server.Session.World.Areas;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Entities;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Frames;

internal sealed class ServerWorld : IDisposable
{
    private readonly Thread gameThread = Thread.CurrentThread;
    private readonly Func<long> getTime;
    private readonly CancellationTokenSource lifetime = new();
    private readonly CancellationToken token;

    public bool IsDisposed { get; private set; }
    public bool IsRunning { get; private set; }
    public int Epoch { get; }
    internal ServerEntityRegistry Entities { get; } = new();
    internal ClientFrameCollector ClientFrames { get; }
    internal ServerAreaAffects Areas { get; } = new();
    internal ServerHeroes Heroes { get; }
    internal ServerMobs Mobs { get; }
    internal ServerLoot Loot { get; }
    internal ServerItemDrops ItemDrops { get; }
    internal ServerDoors Doors { get; }
    internal WorldFrameBuilder Frames { get; }

    internal ServerWorld(Func<long> getTime, int epoch, ServerDoorKeys keys)
    {
        this.getTime = getTime;
        this.Epoch = epoch;
        this.token = this.lifetime.Token;
        this.ClientFrames = new(epoch, getTime);

        var roster = new ServerHeroRoster();
        this.Mobs = new(this.Entities, epoch, getTime, roster);
        this.Loot = new(this.Entities, keys, this.Mobs);
        this.ItemDrops = new(this.Entities, this.Mobs);
        this.Doors = new(this.Entities, keys, this.Loot.Pickup, roster);
        this.Heroes = new(roster, this, getTime);
        this.Frames = new(this);
    }

    public void AddGuest(string guid, Func<ClientFrameRangeRequest, Task<ClientFrameBundle>> requestFrames)
    {
        this.VerifyActive();
        this.Heroes.Roster.AddClient(guid);
        this.ClientFrames.Register(guid, request => requestFrames(request).WaitAsync(this.token));
    }

    public void RemoveGuest(string guid)
    {
        this.VerifyActive();
        this.ClientFrames.Unregister(guid);
        this.Heroes.Visuals.RemoveOwner(guid);
        this.Heroes.Roster.RemoveClient(guid);
    }

    public WorldFrame? Tick(double dt)
    {
        this.VerifyActive();
        if (!this.IsRunning)
        {
            return null;
        }
        this.ItemDrops.RegisterReadyDrops();
        var now = this.getTime();
        this.Doors.ScanLevels(dc.pr.Game.Class.ME, now);
        this.ClientFrames.Tick(now);
        this.Heroes.Visuals.Sweep(now);
        this.Heroes.Tick(now);
        if (this.IsDisposed)
        {
            return null;
        }
        this.Mobs.Threat.Tick(now);
        this.Mobs.Tick(now);
        if (this.IsDisposed)
        {
            return null;
        }
        this.Loot.Allocation.TickMagnets(this.Heroes.Roster, this.ClientFrames, now);
        if (this.IsDisposed)
        {
            return null;
        }
        var frame = this.Frames.Build(dt, now);
        if (frame != null)
        {
            this.Loot.Allocation.MarkPublishedMagnets(frame);
        }
        return frame;
    }

    internal void BeginSimulation(dc.pr.Game game)
    {
        this.VerifyActive();
        this.Heroes.Roster.Initialize(game, game.curLevel);
        this.ItemDrops.RegisterReadyDrops();
        this.Doors.ScanLevels(dc.pr.Game.Class.ME, this.getTime());
        this.IsRunning = true;
    }

    public void Stop()
    {
        this.VerifyGameThread();
        this.IsRunning = false;
    }

    public uint SpawnLoot(dc.pr.Level level, LootSpawnData data)
    {
        this.VerifyActive();
        var map = this.IsRunning ? level.map : null;
        var cannotSpawnLoot = map == null || data.Cx < 0 || data.Cx >= map.wid
            || data.Cy < 0 || data.Cy >= map.hei;
        if (cannotSpawnLoot)
        {
            return 0;
        }
        return this.Loot.Spawn(level, data);
    }

    public void ReceiveClientFrame(string guid, ClientWorldFrame frame)
    {
        this.VerifyActive();
        var staleFrame = !this.IsRunning || !this.ClientFrames.Accepts(guid, frame);
        if (staleFrame)
        {
            return;
        }

        this.Loot.Pickup.AcknowledgeAwards(guid, frame.AppliedLootAward);
        this.ItemDrops.AcknowledgeAwards(guid, frame.AppliedItemDropAward);
        this.ClientFrames.ReceiveClientFrame(guid, frame);
    }

    private void VerifyActive()
    {
        this.VerifyGameThread();
        ObjectDisposedException.ThrowIf(this.IsDisposed, this);
    }

    private void VerifyGameThread()
    {
        var currentThreadDiffersFromGameThread = Thread.CurrentThread != this.gameThread;
        if (currentThreadDiffersFromGameThread)
        {
            throw new InvalidOperationException("Server world must be accessed on the game thread.");
        }
    }

    public void Dispose()
    {
        this.VerifyGameThread();
        if (this.IsDisposed)
        {
            return;
        }
        this.IsDisposed = true;
        this.IsRunning = false;
        this.lifetime.Cancel();
        this.Mobs.Dispose();
        this.Heroes.Dispose();
        this.ItemDrops.Dispose();
        this.Doors.Dispose();
        this.Loot.Dispose();
        this.Areas.Dispose();
        this.Frames.Clear();
        this.ClientFrames.Clear();
        this.Entities.Clear();
        this.lifetime.Dispose();
    }
}
