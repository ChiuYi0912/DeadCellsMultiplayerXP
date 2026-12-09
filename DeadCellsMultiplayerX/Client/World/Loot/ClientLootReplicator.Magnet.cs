namespace DeadCellsMultiplayerX.Client.World.Loot;

using dc;
using dc.en;
using dc.en.loot;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Loot;
using DeadCellsMultiplayerX.Engine.Adapters.Snapshots;
using NativePickup = dc.en.Loot;

internal sealed partial class ClientLootReplicator
{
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

        if (string.Equals(magnet.TargetGuid, this.session.LocalGuid, StringComparison.Ordinal)
            && GuestGameSession.Game?.hero is { destroyed: false, life: > 0 } hero
            && ReferenceEquals(hero._level, loot._level))
        {
            if (visual.StartedRevision != magnet.Revision || visual.LocalTarget != hero.HashlinkPointer)
            {
                StopFlight(loot, visual);
                visual.StartedRevision = magnet.Revision;
                visual.LocalTarget = hero.HashlinkPointer;
                visual.PlayingLocally = true;
                SetPose(loot, pos);
                loot.startMagnet(hero);
                SetPose(loot, pos);
            }
            if (visual.PlayingLocally && loot.magneting)
            {
                var dx = loot.cx + loot.xr - pos.CX - pos.XR;
                var dy = loot.cy + loot.yr - pos.CY - pos.XY;
                if ((dx * dx) + (dy * dy) > 1)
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
        var hero = GuestGameSession.Game.hero;
        foreach (var (netId, visual) in this.visuals)
        {
            if ((!visual.PlayingLocally && !visual.Interpolating)
                || this.store.Get(netId) is not NativePickup { destroyed: false } loot)
            {
                continue;
            }
            if (visual.PlayingLocally && (hero is not { destroyed: false, life: > 0 }
                || hero.HashlinkPointer != visual.LocalTarget || !ReferenceEquals(hero._level, loot._level)))
            {
                StopFlight(loot, visual);
            }
            if (!visual.Interpolating
                || !this.history.TryGetEntityBracket(netId, nowMs / 1000.0, out var previous, out var next,
                    out var alpha, out _)
                || next.LootMagnet is not { InFlight: true } flight || flight.Revision != visual.Revision)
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
        if (visual.PlayingLocally || visual.Interpolating)
        {
            visual.PlayingLocally = false;
            visual.Interpolating = false;
            NativeLoot.ResetMagnet(loot, visual.CellScale);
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

    private void RegisterMagnetHooks()
    {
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
        if (!this.TryGetLoot(self, out var id)
            || (this.IsLocalTarget(id, target) && !self.magneting))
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
        if ((!NativeLoot.IsDoorKey(self) || this.TryGetLoot(self, out _)) && this.AcceptNativePickup(self, hero))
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
        if (this.confirmedPickup != (loot.HashlinkPointer, hero.HashlinkPointer))
        {
            return false;
        }
        this.confirmedPickup = null;
        return true;
    }

    private bool IsLocalTarget(uint netId, Entity? target)
        => target is Hero && this.visuals.TryGetValue(netId, out var visual)
            && visual.PlayingLocally && visual.LocalTarget == target.HashlinkPointer;
}
