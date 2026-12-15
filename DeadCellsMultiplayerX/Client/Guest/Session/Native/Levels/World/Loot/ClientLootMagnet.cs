namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Loot;

using dc.en.loot;
using dc.en;
using dc;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Animation;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Entities;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Frames;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Loot;
using NativePickup = dc.en.Loot;

internal sealed class ClientLootMagnet : IDisposable
{
    private readonly string localGuid;
    private readonly ClientEntityStore store;
    private readonly WorldFrameHistory history;
    private readonly HookGroup hooks = new();
    private (nint Loot, nint Hero)? confirmedPickup;

    internal void Track(uint netId, NativePickup loot)
        => this.visuals.Add(netId, new LootVisual(loot is GenericCell cell ? cell.scale : 1));

    internal void Forget(uint netId) => this.visuals.Remove(netId);
    internal void Reset() => this.visuals.Clear();

    internal void ReadFrame(WorldFrame frame, Func<uint, bool> tryRecreate)
    {
        foreach (var state in frame.Entities)
        {
            var pos = state.Pos;
            var kindDiffersFromLoot = state.Kind != EntityKind.Loot;
            if (kindDiffersFromLoot || pos == null)
            {
                continue;
            }
            var native = this.store.Get(state.NetId);
            var nativeHasMatchingDestroyedAndContainsNetId = native is Entity { destroyed: true } && this.visuals.ContainsKey(state.NetId);
            if (nativeHasMatchingDestroyedAndContainsNetId)
            {
                tryRecreate(state.NetId);
                native = this.store.Get(state.NetId);
            }
            if (native is Entity { destroyed: false } entity)
            {
                if (entity is NativePickup loot && this.visuals.TryGetValue(state.NetId, out var visual))
                {
                    this.SyncMagnetState(loot, visual, state.LootMagnet, pos);
                }
                else
                {
                    SetPose(entity, pos);
                }
            }
        }
    }

    private readonly Dictionary<uint, LootVisual> visuals = [];

    private sealed class LootVisual(double cellScale)
    {
        public double CellScale { get; } = cellScale;
        public uint Revision { get; set; }
        public uint StartedRevision { get; set; }
        public nint LocalTarget { get; set; }
        public bool PlayingLocally { get; set; }
        public bool Interpolating { get; set; }
    }

    private void SyncMagnetState(NativePickup loot, LootVisual visual, LootMagnetState? magnet, PosVector pos)
    {
        visual.Revision = magnet?.Revision ?? 0;
        if (magnet is not { InFlight: true })
        {
            StopFlight(loot, visual);
            visual.StartedRevision = 0;
            visual.LocalTarget = 0;
            SetPose(loot, pos);
            return;
        }

        if (string.Equals(magnet.TargetGuid, this.localGuid, StringComparison.Ordinal)
            && dc.pr.Game.Class.ME?.hero is { destroyed: false, life: > 0 } hero
            && ReferenceEquals(hero._level, loot._level))
        {
            var shouldStartMagnetNow = visual.StartedRevision != magnet.Revision || visual.LocalTarget != hero.HashlinkPointer;
            if (shouldStartMagnetNow)
            {
                StopFlight(loot, visual);
                visual.StartedRevision = magnet.Revision;
                visual.LocalTarget = hero.HashlinkPointer;
                visual.PlayingLocally = true;
                SetPose(loot, pos);
                loot.startMagnet(hero);
                SetPose(loot, pos);
            }
            var playingLocallyAndMagneting = visual.PlayingLocally && loot.magneting;
            if (playingLocallyAndMagneting)
            {
                var dx = loot.cx + loot.xr - pos.CX - pos.XR;
                var dy = loot.cy + loot.yr - pos.CY - pos.XY;
                var dxExceeds1 = (dx * dx) + (dy * dy) > 1;
                if (dxExceeds1)
                {
                    SetPose(loot, pos);
                }
                return;
            }
        }

        if (!visual.Interpolating)
        {
            StopFlight(loot, visual);
            visual.Interpolating = true;
            loot.hasGravity = false;
            loot.collisionMode = new CollisionMode.None();
            SetPose(loot, pos);
            StopMotion(loot);
        }
    }

    public void Tick(long nowMs)
    {
        var hero = dc.pr.Game.Class.ME.hero;
        foreach (var (netId, visual) in this.visuals)
        {
            var isStationary = !visual.PlayingLocally && !visual.Interpolating;
            if (isStationary
                || this.store.Get(netId) is not NativePickup { destroyed: false } loot)
            {
                continue;
            }
            var playingLocallyAndHero = visual.PlayingLocally && (hero is not { destroyed: false, life: > 0 }
                || hero.HashlinkPointer != visual.LocalTarget || !ReferenceEquals(hero._level, loot._level));
            if (playingLocallyAndHero)
            {
                StopFlight(loot, visual);
            }
            if (!visual.Interpolating
                || !this.history.TryGetEntityBracket(netId, nowMs / 1000.0, out var previous, out var next,
                    out var alpha, out _)
                || next.LootMagnet is not { InFlight: true } flight)
            {
                continue;
            }

            var revisionDiffersFromExpectedRevision = flight.Revision != visual.Revision;
            if (revisionDiffersFromExpectedRevision)
            {
                continue;
            }
            var previousPos = previous.LootMagnet?.Revision == flight.Revision ? previous.Pos : next.Pos;
            var pose = PoseInterpolator.Interpolate(previousPos, next.Pos, alpha);
            loot.setPosCase(pose.Cx, pose.Cy, pose.Xr, pose.Yr);
            loot.dir = pose.Dir;
            StopMotion(loot);
        }
    }

    private static void StopFlight(NativePickup loot, LootVisual visual)
    {
        var shouldResetMagnet = visual.PlayingLocally || visual.Interpolating;
        if (shouldResetMagnet)
        {
            visual.PlayingLocally = false;
            visual.Interpolating = false;
            LootRules.ResetMagnet(loot, visual.CellScale);
        }
    }

    private static void SetPose(Entity target, PosVector pos)
    {
        target.setPosCase(pos.CX, pos.CY, pos.XR, pos.XY);
        target.dir = pos.DIR;
        target.dx = pos.DX;
        target.dy = pos.DY;
        target.bdx = pos.BDX;
        target.bdy = pos.BDY;
    }

    private static void StopMotion(NativePickup loot)
    {
        loot.dx = 0;
        loot.dy = 0;
        loot.bdx = 0;
        loot.bdy = 0;
    }

    internal ClientLootMagnet(string localGuid, ClientEntityStore store, WorldFrameHistory history)
    {
        this.localGuid = localGuid;
        this.store = store;
        this.history = history;

        this.hooks.Subscribe(
            () => Hook_Loot.canBePickedUpBy += this.Hook_Loot_canBePickedUpBy,
            () => Hook_Loot.canBePickedUpBy -= this.Hook_Loot_canBePickedUpBy
        );
        this.hooks.Subscribe(
            () => Hook_Loot.pickMagnetTarget += this.Hook_Loot_pickMagnetTarget,
            () => Hook_Loot.pickMagnetTarget -= this.Hook_Loot_pickMagnetTarget
        );
        this.hooks.Subscribe(
            () => Hook_Loot.allocateTo += this.Hook_Loot_allocateTo,
            () => Hook_Loot.allocateTo -= this.Hook_Loot_allocateTo
        );
        this.hooks.Subscribe(
            () => Hook_Loot.startMagnet += this.Hook_Loot_startMagnet,
            () => Hook_Loot.startMagnet -= this.Hook_Loot_startMagnet
        );
        this.hooks.Subscribe(
            () => Hook_Loot.pickUpdate += this.Hook_Loot_pickUpdate,
            () => Hook_Loot.pickUpdate -= this.Hook_Loot_pickUpdate
        );
        this.hooks.Subscribe(
            () => Hook_GenericCell.pickUp += this.Hook_GenericCell_pickUp,
            () => Hook_GenericCell.pickUp -= this.Hook_GenericCell_pickUp
        );
        this.hooks.Subscribe(
            () => Hook_PreciousItem.pickUp += this.Hook_PreciousItem_pickUp,
            () => Hook_PreciousItem.pickUp -= this.Hook_PreciousItem_pickUp
        );
    }

    private bool Hook_Loot_canBePickedUpBy(Hook_Loot.orig_canBePickedUpBy orig, NativePickup self, Entity other)
        => (!this.TryGetLoot(self, out var id) || this.IsLocalTarget(id, other)) && orig(self, other);

    private void Hook_Loot_pickMagnetTarget(Hook_Loot.orig_pickMagnetTarget orig, NativePickup self)
    {
        if (!this.TryGetLoot(self, out _))
        {
            orig(self);
        }
    }

    private void Hook_Loot_allocateTo(Hook_Loot.orig_allocateTo orig, NativePickup self, Entity target)
    {
        if (!this.TryGetLoot(self, out _))
        {
            orig(self, target);
        }
    }

    private void Hook_Loot_startMagnet(Hook_Loot.orig_startMagnet orig, NativePickup self, Entity target)
    {
        var canStartLocalMagnet = !this.TryGetLoot(self, out var id)
            || (this.IsLocalTarget(id, target) && !self.magneting);
        if (canStartLocalMagnet)
        {
            orig(self, target);
        }
    }

    private void Hook_Loot_pickUpdate(Hook_Loot.orig_pickUpdate orig, NativePickup self)
    {
        if (!this.TryGetLoot(self, out _))
        {
            orig(self);
        }
    }

    private void Hook_GenericCell_pickUp(Hook_GenericCell.orig_pickUp orig, GenericCell self, Hero hero)
    {
        if (this.AcceptNativePickup(self, hero))
        {
            orig(self, hero);
        }
    }

    private void Hook_PreciousItem_pickUp(Hook_PreciousItem.orig_pickUp orig, PreciousItem self, Hero hero)
    {
        var lootRulesAndAcceptNativePickup = (!LootRules.IsDoorKey(self) || this.TryGetLoot(self, out _)) && this.AcceptNativePickup(self, hero);
        if (lootRulesAndAcceptNativePickup)
        {
            orig(self, hero);
        }
    }

    private bool AcceptNativePickup(NativePickup loot, Hero hero)
    {
        if (!this.TryGetLoot(loot, out _))
        {
            return true;
        }
        var confirmedPickupDiffersFromLoot = this.confirmedPickup != (loot.HashlinkPointer, hero.HashlinkPointer);
        if (confirmedPickupDiffersFromLoot)
        {
            return false;
        }
        this.confirmedPickup = null;
        return true;
    }

    private bool IsLocalTarget(uint netId, Entity? target)
        => target is Hero && this.visuals.TryGetValue(netId, out var visual)
            && visual.PlayingLocally && visual.LocalTarget == target.HashlinkPointer;

    internal void PlayConfirmedPickup(NativePickup loot, Hero hero)
    {
        var previous = this.confirmedPickup;
        this.confirmedPickup = (loot.HashlinkPointer, hero.HashlinkPointer);
        try
        {
            loot.pickUp(hero);
        }
        finally
        {
            this.confirmedPickup = previous;
        }
    }

    private bool TryGetLoot(Entity entity, out uint netId)
        => this.store.TryGetNetId(entity, out netId) && this.visuals.ContainsKey(netId);

    public void Dispose() => this.hooks.Dispose();
}
