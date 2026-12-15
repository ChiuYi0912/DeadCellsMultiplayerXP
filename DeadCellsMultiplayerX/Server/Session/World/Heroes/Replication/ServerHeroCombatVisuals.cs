namespace DeadCellsMultiplayerX.Server.Session.World.Heroes.Replication;

using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Entities;
using MessagePack;
using DeadCellsMultiplayerX.Server.Session.World.Replication.Frames;

internal sealed class ServerHeroCombatVisuals : IEntitySnapshotSource, IDisposable
{
    private readonly ServerEntityRegistry entities;
    private readonly ClientFrameCollector frames;

    internal ServerHeroCombatVisuals(ServerEntityRegistry entities, ClientFrameCollector frames)
    {
        this.entities = entities;
        this.frames = frames;
        this.frames.HeroFrameDelivered += this.Receive;
    }

    public void Dispose() => this.frames.HeroFrameDelivered -= this.Receive;

    private const long MAX_SNAPSHOT_AGE_MS = 1500;
    private readonly Dictionary<string, Owner> owners = [];

    private sealed class Owner(LevelKey level, int generation)
    {
        public LevelKey Level { get; } = level;
        public int Generation { get; } = generation;
        public long LastCaptureMs { get; set; }
        public Dictionary<uint, Visual> Visuals { get; } = [];
        public Dictionary<uint, Visual> PendingRemoval { get; } = [];
    }

    private sealed class Visual(string guid, LevelKey level, HeroCombatVisualSample sample, uint parentNetId)
    {
        public string OwnerGuid { get; } = guid;
        public LevelKey Level { get; } = level;
        public HeroCombatVisualSample Sample { get; set; } = sample;
        public uint ParentNetId { get; } = parentNetId;
        public AnimationSnapshot? Animation { get; set; }
    }

    public EntityKind Kind => EntityKind.HeroCombatVisual;

    public void Receive(string guid, HeroUpload upload, long nowMs)
    {
        var state = upload.Dynamic;
        var level = LevelKey.Make(state.LevelId, state.SubLevelIndex);
        var isVisualUploadInvalid = !level.IsValid || level.LevelId.Length > 128 || state.HeroGeneration < 0
            || upload.ClientTime < nowMs - MAX_SNAPSHOT_AGE_MS || upload.ClientTime > nowMs + 200
            || upload.CombatVisuals is { Count: > HeroCombatVisualSample.MaxPerHero };
        if (isVisualUploadInvalid)
        {
            return;
        }

        var shouldRemoveOwner = this.owners.TryGetValue(guid, out var owner)
            && (owner.Level != level || owner.Generation != state.HeroGeneration);
        if (shouldRemoveOwner)
        {
            this.RemoveOwner(guid, EntityDespawnReason.LevelUnloaded);
            owner = null;
        }

        var samples = upload.CombatVisuals;
        if (owner == null)
        {
            var samplesDoesNotMatch = samples is not { Count: > 0 };
            if (samplesDoesNotMatch)
            {
                return;
            }
            owner = new Owner(level, state.HeroGeneration);
            this.owners.Add(guid, owner);
        }
        owner.LastCaptureMs = upload.ClientTime;
        var seen = new Dictionary<uint, uint>();

        foreach (var sample in samples ?? [])
        {
            if (sample?.IsValid() != true || seen.ContainsKey(sample.LocalId))
            {
                continue;
            }
            // The sender walks parents first. A parent must belong to this owner and the current upload.
            uint parentNetId = 0;
            var parentLocalIdIsNonzeroAndNotTryGetValue = sample.ParentLocalId != 0 && !seen.TryGetValue(sample.ParentLocalId, out parentNetId);
            if (parentLocalIdIsNonzeroAndNotTryGetValue)
            {
                continue;
            }

            if (!owner.Visuals.TryGetValue(sample.LocalId, out var visual))
            {
                owner.PendingRemoval.Remove(sample.LocalId, out visual);
            }
            if (visual != null)
            {
                var needsNewVisualEntity = visual.Sample.Atlas != sample.Atlas || visual.Sample.Layer != sample.Layer
                || visual.ParentNetId != parentNetId;
                if (needsNewVisualEntity)
                {
                    this.entities.Remove(visual, EntityDespawnReason.Removed);
                    visual = null;
                }
            }
            visual ??= new Visual(guid, level, sample, parentNetId);
            var netId = this.entities.TryGetNetId(visual, out var existingId)
                ? existingId : this.entities.Register(this.Kind, visual, null, null);
            seen.Add(sample.LocalId, netId);
            owner.Visuals[sample.LocalId] = visual;
            visual.Sample = sample;
            visual.Animation = sample.ValidAnimation(upload.ClientTime) ?? new AnimationSnapshot
            {
                Current = new AnimationSample
                {
                    PlaybackId = 1,
                    SampleTimeMs = upload.ClientTime,
                    GroupName = sample.Group,
                    Frame = sample.Frame,
                    Options = AnimationClipOptions.HoldPose,
                },
            };
        }

        foreach (var (id, visual) in owner.Visuals)
        {
            if (!seen.ContainsKey(id))
            {
                var canDelayVisualRemoval = owner.PendingRemoval.Count < HeroCombatVisualSample.MaxPerHero
                    && this.entities.TryGetNetId(visual, out var netId) && this.entities.TryGet(netId, out var entry)
                    && !entry.SpawnBroadcast;
                if (canDelayVisualRemoval)
                {
                    owner.PendingRemoval.Add(id, visual);
                }
                else
                {
                    this.entities.Remove(visual, EntityDespawnReason.Removed);
                }
                owner.Visuals.Remove(id);
            }
        }
    }

    public void Sweep(long nowMs)
    {
        foreach (var (guid, owner) in this.owners)
        {
            var nowMsDifferenceExceedsMaxSnapshotAgeMs = nowMs - owner.LastCaptureMs > MAX_SNAPSHOT_AGE_MS;
            if (nowMsDifferenceExceedsMaxSnapshotAgeMs)
            {
                this.RemoveOwner(guid);
                continue;
            }

            foreach (var (id, visual) in owner.PendingRemoval)
            {
                var shouldRemoveNow = this.entities.TryGetNetId(visual, out var netId) && this.entities.TryGet(netId, out var entry)
                    && entry.SpawnBroadcast;
                if (shouldRemoveNow)
                {
                    this.entities.Remove(visual, EntityDespawnReason.Removed);
                    owner.PendingRemoval.Remove(id);
                }
            }
            var isVisualOwnerEmpty = owner.Visuals.Count == 0 && owner.PendingRemoval.Count == 0;
            if (isVisualOwnerEmpty)
            {
                this.owners.Remove(guid);
            }
        }
    }

    public void RemoveOwner(string guid, EntityDespawnReason reason = EntityDespawnReason.Removed)
    {
        if (this.owners.Remove(guid, out var owner))
        {
            foreach (var visual in owner.Visuals.Values)
            {
                this.entities.Remove(visual, reason);
            }
            foreach (var visual in owner.PendingRemoval.Values)
            {
                this.entities.Remove(visual, reason);
            }
        }
    }

    public bool IsAlive(ServerEntityEntry entry) => entry.Native is Visual;

    public bool TryPrepareSpawn(ServerEntityEntry entry)
    {
        if (entry.Native is not Visual visual)
        {
            return false;
        }

        var sample = visual.Sample;
        entry.Spawn.LevelId = visual.Level.LevelId;
        entry.Spawn.SubLevelIndex = visual.Level.SubLevelIndex;
        entry.Spawn.EntityData = MessagePackSerializer.Serialize(new HeroCombatVisualSpawn
        {
            OwnerGuid = visual.OwnerGuid,
            Atlas = sample.Atlas,
            Group = sample.Group,
            Frame = sample.Frame,
            Layer = sample.Layer,
            ParentNetId = visual.ParentNetId,
        });
        entry.SpawnSerialized = true;
        return true;
    }

    public EntityDynamic? BuildDynamic(ServerEntityEntry entry, long serverTimeMs)
        => entry.Native is Visual visual ? new EntityDynamic
        {
            NetId = entry.NetId,
            Kind = this.Kind,
            LevelId = visual.Level.LevelId,
            SubLevelIndex = visual.Level.SubLevelIndex,
            Animation = visual.Animation,
            CombatVisual = visual.Sample.State,
        } : null;
}
