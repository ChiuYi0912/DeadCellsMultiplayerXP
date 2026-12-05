namespace DeadCellsMultiplayerX.Client.World.Heroes.Remote;

using dc.tool;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Loadout;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using ModCore.Utilities;

/// <summary>Owns the hidden Mob target and the equipment used by native sound cues.</summary>
internal sealed partial class RemoteHeroActions(RemoteHero owner) : IDisposable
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
    {
        var weapon = this.ResolveWeapon(data.Slot, data.Item);
        if (weapon == null)
        {
            return false;
        }
        //weapon.playHitSfx(null, null, default, null, null);
        return true;
    }

    public bool Present(BowReleasedData data)
    {
        var weapon = this.ResolveWeapon(data.Slot, data.Item);
        if (weapon == null)
        {
            return false;
        }
        //weapon.playReleaseSfx(null, null, default, null, null);
        return true;
    }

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

    public bool Present(MobAttackObservedData data)
    {
        if (this.disposed || !this.owner.IsActive)
        {
            return false;
        }
        if (data.Result is MobAttackResultKind.Blocked or MobAttackResultKind.Parried)
        {
            this.PlayParryEffects(data.Result == MobAttackResultKind.Parried);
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

    private Weapon? ResolveWeapon(int slot, ItemRef? item)
    {
        var current = this.Proxy;
        if (item == null || current == null
            || HeroSyncNative.ResolveWeapon(current.Hero, slot, item.PermanentId, out var weapon) != HeroRejection.None)
        {
            return null;
        }
        return weapon != null && HeroSyncNative.MatchesIdentity(weapon.item, item) ? weapon : null;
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
        try
        {
            this.ClearVisualEffects();
        }
        finally
        {
            this.ResetProxy();
        }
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
