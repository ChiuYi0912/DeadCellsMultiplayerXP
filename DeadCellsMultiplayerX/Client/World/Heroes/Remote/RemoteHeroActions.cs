namespace DeadCellsMultiplayerX.Client.World.Heroes.Remote;

using dc.tool;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Loadout;

/// <summary>Owns this actor's hidden executor, equipment and action presentation.</summary>
internal sealed class RemoteHeroActions(RemoteHero owner) : IDisposable
{
    private readonly RemoteHero owner = owner;
    private RemoteHeroActionProxy? proxy;
    private PlayerLoadout? loadout;
    private uint loadoutVersion;
    private uint? appliedLoadoutVersion;
    private bool disposed;

    internal RemoteHeroActionProxy? Proxy => this.proxy is { IsAlive: true } ? this.proxy : null;

    public void ApplyLoadout(PlayerLoadout? loadout, uint version)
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

    public bool Present(ShieldControlledData data) => !this.disposed && this.owner.IsActive
        && data.Slot is >= 0 and <= 1 && this.owner.Animation.PlayShield(data, this.owner.SyncedTimeMs / 1000.0);

    public bool Present(ShieldBlockData data)
    {
        if (this.disposed || !this.owner.IsActive || data.Slot is < 0 or > 1
            || !this.owner.Animation.PlayShield(data))
        {
            return false;
        }
        if (data.SkillInterrupted)
        {
            this.owner.InterruptMobSkill(data.SourceNetId);
        }
        return true;
    }

    private bool CanUse(RemoteHeroActionProxy current) => !this.disposed && this.owner.IsActive
        && ReferenceEquals(current, this.proxy) && current.IsAlive;

    private bool TryPrepareProxy(int slot, ItemRef? item, InventItemKind.Indexes kind, out RemoteHeroActionProxy current)
    {
        current = null!;
        if (item?.Kind != (int)kind || !this.EnsureProxy() || this.Proxy is not { } proxy)
        {
            return false;
        }
        _ = proxy.Inventory.ApplyItem(slot, item);
        // 原生装备刷新可能重入并销毁代理，不能继续使用旧实例。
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
            var created = RemoteHeroActionProxy.CreateClient(level.game, level, this.owner.Guid);
            // Native initialization can re-enter game code and destroy the owner.
            // Keep ownership local until creation has completed and the actor is still alive.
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
            _ = current.Inventory.ApplyEquipment(this.loadout);
            if (this.disposed || !this.owner.IsActive || !ReferenceEquals(current, this.proxy))
            {
                return false;
            }
            this.appliedLoadoutVersion = version;
        }
        return !this.disposed && this.owner.IsActive && this.Proxy != null;
    }
}
