namespace DeadCellsMultiplayerX.Client.World.Heroes.Remote;

using dc.tool;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Loadout;
using ModCore.Utilities;

/// <summary>Owns this actor's hidden executor, equipment and action presentation.</summary>
internal sealed class RemoteHeroActions(RemoteHero owner) : IDisposable
{
    private readonly RemoteHero owner = owner;
    private RemoteHeroProxy? proxy;
    private PlayerLoadout? loadout;
    private uint loadoutVersion;
    private uint? appliedLoadoutVersion;
    private bool disposed;

    internal RemoteHeroProxy? Proxy => this.proxy is { IsAlive: true } ? this.proxy : null;

    public void SyncLoadout(PlayerLoadout? loadout, uint version)
    {
        if (this.disposed)
        {
            return;
        }
        this.loadout = loadout;
        this.loadoutVersion = version;
        _ = this.EnsureProxy();
    }

    public void FollowOwner()
    {
        if (!this.owner.IsActive || this.disposed || this.Proxy is not { } current)
        {
            return;
        }
        current.SetTransform(this.owner.cx, this.owner.cy, this.owner.xr, this.owner.yr,
            this.owner.dir, this.owner.dx, this.owner.dy);
    }

    public bool Present(WeaponExecutedData data)
        => this.TryPrepareProxy(data.Slot, data.Item, InventItemKind.Indexes.Weapon, out var current)
            && current.Weapons.Present(data);

    public bool Present(SkillUsedData data)
        => this.TryPrepareProxy(data.Slot, data.Item, InventItemKind.Indexes.Active, out var current)
            && current.Skills.Present(data);

    public bool Present(BowReleasedData data)
        => this.TryPrepareProxy(data.Slot, data.Item, InventItemKind.Indexes.Weapon, out var current)
            && current.Weapons.Present(data);

    public bool Present(ShieldControlledData data)
    {
        if (this.disposed || !this.owner.IsActive || data.Slot is < 0 or > 1)
        {
            return false;
        }
        if (data.Phase == ShieldIntentKind.ParryStart)
        {
            this.PlayParryEffects(withText: false);
        }
        return data.Phase is ShieldIntentKind.HoldStart or ShieldIntentKind.HoldEnd
            or ShieldIntentKind.ParryStart or ShieldIntentKind.ParryEnd;
    }

    public bool Present(ShieldBlockData data)
    {
        if (this.disposed || !this.owner.IsActive || data.Slot is < 0 or > 1
            || data.BlockKind is not (ShieldBlockKind.Full or ShieldBlockKind.Partial))
        {
            return false;
        }
        this.PlayParryEffects(data.BlockKind == ShieldBlockKind.Full);
        if (data.SkillInterrupted)
        {
            this.owner.InterruptMobSkill(data.SourceNetId);
        }
        return true;
    }

    private void PlayParryEffects(bool withText)
    {
        var level = this.owner._level;
        if (level?.fx == null)
        {
            return;
        }
        if (withText)
        {
            _ = this.owner.popText("Parade !".AsHaxeString(), 65535);
        }
        level.fx.shieldParryStart(this.owner, 4480637, null);
        level.fx.frontShieldHit(this.owner, 6921449);
    }

    private bool CanUse(RemoteHeroProxy current) => !this.disposed && this.owner.IsActive
        && ReferenceEquals(current, this.proxy) && current.IsAlive;

    private bool TryPrepareProxy(int slot, ItemRef? item, InventItemKind.Indexes kind, out RemoteHeroProxy current)
    {
        current = null!;
        if (item?.Kind != (int)kind || !this.EnsureProxy() || this.Proxy is not { } proxy)
        {
            return false;
        }
        _ = proxy.Inventory.EquipItem(slot, item);

        if (!this.CanUse(proxy))
        {
            return false;
        }
        current = proxy;
        return true;
    }

    public void ResetProxy()
    {
        var previous = this.proxy;
        this.proxy = null;
        this.appliedLoadoutVersion = null;
        previous?.Dispose();
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }
        this.disposed = true;
        this.loadout = null;
        this.ResetProxy();
    }

    private bool EnsureProxy()
    {
        if (this.disposed || !this.owner.IsActive)
        {
            return false;
        }
        var level = this.owner._level;
        if (level == null)
        {
            return false;
        }
        if (this.proxy?.MatchesLevel(level) != true)
        {
            this.ResetProxy();
            if (this.disposed || !this.owner.IsActive)
            {
                return false;
            }
            var created = RemoteHeroProxy.CreateClient(level.game, level, this.owner.Guid);

            if (this.disposed || !this.owner.IsActive)
            {
                created?.Dispose();
                return false;
            }
            this.proxy = created;
        }
        var current = this.proxy;
        if (current == null)
        {
            return false;
        }
        if (this.loadout != null && this.appliedLoadoutVersion != this.loadoutVersion)
        {
            var version = this.loadoutVersion;
            // A newly created proxy must receive equipment even if Spawn.Version is unchanged.
            _ = current.Inventory.EquipLoadout(this.loadout);
            if (this.disposed || !this.owner.IsActive || !ReferenceEquals(current, this.proxy))
            {
                return false;
            }
            this.appliedLoadoutVersion = version;
        }
        return !this.disposed && this.owner.IsActive && this.Proxy != null;
    }
}
