namespace DeadCellsMultiplayerX.Client.World.Heroes.Remote;

using dc.hl.types;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Snapshots;
using DeadCellsMultiplayerX.Engine.Utilities;
using ModCore.Utilities;

/// <summary>Single entry point for the visible actor's snapshot and shield animation.</summary>
internal sealed class RemoteHeroAnimation(RemoteHero owner)
{
    private readonly RemoteHero owner = owner;
    private string lastGroup = string.Empty;
    private long lastStartTime = -1;
    private AnimInfo? lastSnapshot;

    public void SyncAnimation(AnimInfo previous, AnimInfo next, double renderTimeSec)
    {
        if (!this.owner.IsActive)
        {
            return;
        }
        var anim = this.owner.spr?.get_anim();
        if (anim == null)
        {
            return;
        }
        var chosen = AnimStateApplier.Select(previous, next, renderTimeSec);
        if (chosen == null)
        {
            return;
        }
        this.lastSnapshot = chosen;
        if (string.IsNullOrEmpty(chosen.GroupName))
        {
            return;
        }
        if (IsRollGroup(chosen.GroupName) && this.IsRolling())
        {
            this.OnSpriteChanged();
            return;
        }
        if (AnimStateApplier.Play(anim, chosen, this.lastGroup, this.lastStartTime))
        {
            this.lastGroup = chosen.GroupName;
            this.lastStartTime = chosen.StartTime;
        }
    }

    public bool PlayShield(ShieldBlockData shield)
    {
        if (shield.BlockKind is not (ShieldBlockKind.Full or ShieldBlockKind.Partial))
        {
            return false;
        }
        var anim = this.owner.spr?.get_anim();
        if (!this.owner.IsActive || anim == null || anim.destroyed)
        {
            return false;
        }
        _ = anim.play("blockEnd".AsHaxeString(), null, null);
        this.PlayParryEffects(shield.BlockKind == ShieldBlockKind.Full);
        return true;
    }

    public bool PlayShield(ShieldControlledData shield, double nowSec)
    {
        var anim = this.owner.spr?.get_anim();
        if (!this.owner.IsActive || anim == null || anim.destroyed)
        {
            return false;
        }
        switch (shield.Phase)
        {
            case ShieldIntentKind.HoldStart:
                _ = anim.play("block".AsHaxeString(), null, null);
                return true;
            case ShieldIntentKind.HoldEnd:
            case ShieldIntentKind.ParryEnd:
                this.RestoreSnapshot(nowSec);
                return true;
            case ShieldIntentKind.ParryStart:
                _ = anim.play("blockEnd".AsHaxeString(), null, null);
                this.PlayParryEffects(false);
                return true;
            default:
                return false;
        }
    }

    public void OnSpriteChanged()
    {
        this.lastGroup = string.Empty;
        this.lastStartTime = -1;
    }

    private void RestoreSnapshot(double nowSec)
    {
        if (this.lastSnapshot == null)
        {
            return;
        }
        this.OnSpriteChanged();
        this.SyncAnimation(this.lastSnapshot, this.lastSnapshot, nowSec);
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

    private bool IsRolling()
    {
        var affects = this.owner.affects;
        if (affects == null || affects.length <= 3)
        {
            return false;
        }
        var list = AffectCodec.ToObject<ArrayObj>(affects.array[3]);
        return list != null && list.length > 0;
    }

    private static bool IsRollGroup(string name)
        => name is "rolling" or "rollEnd" or "rollIdle" or "rollRun";
}
