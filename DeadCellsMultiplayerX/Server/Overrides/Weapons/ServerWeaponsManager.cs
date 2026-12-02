namespace DeadCellsMultiplayerX.Server.Overrides.Weapons;

using dc.en;
using dc.pr;
using dc.tool;
using dc.tool.weap;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Engine.Overrides;
using DeadCellsMultiplayerX.Engine.Overrides.Weapons;
using DeadCellsMultiplayerX.Simulation.Actions;
using ModCore.Storage;

internal sealed class ServerWeaponsManager : MultiplayerWeaponsManager,
IHxbitSerializable<ServerWeaponsManager.IHxData>
{
    private readonly ItemSyncOverrides<Func<Weapon, WeaponExecuteData, HeroRejection>> executionOverrides = new();
    private bool nativeDisposed;
    private readonly HeroShieldStateMachine[] shieldPhases = [new(), new()];

    public ServerWeaponsManager(Hero hero) : base(hero)
        => this.RegisterExecution("MoneyShooter", static (_, _) => HeroRejection.ResourceAuthorityUnavailable);

    public HeroRejection Execute(BowReleaseData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (this.executionOverrides.IsClosed || !ReferenceEquals(this.hero.weaponsManager, this))
        {
            return HeroRejection.GhostUnavailable;
        }
        var rejection = HeroSyncNative.ResolveWeapon(this.hero, data.Slot, data.ItemPermanentId, out var weapon);
        if (rejection != HeroRejection.None)
        {
            return rejection;
        }
        if (weapon is not BaseBow bow)
        {
            return HeroRejection.UnsupportedKind;
        }
        if (!BowReleaseState.TryRestore(bow, data.Cycle, data.ChargeFrames))
        {
            return HeroRejection.InvalidRequest;
        }
        bow.dynamicChargeExecute();
        return HeroRejection.None;
    }

    public HeroRejection Execute(ShieldControlData data, long nowMs, double elapsedMs)
    {
        if (this.executionOverrides.IsClosed || !ReferenceEquals(this.hero.weaponsManager, this))
        {
            return HeroRejection.GhostUnavailable;
        }
        var rejection = HeroSyncNative.ResolveWeapon(this.hero, data.Slot, data.ItemPermanentId, out var weapon);
        if (rejection != HeroRejection.None)
        {
            return rejection;
        }
        if (weapon is not BaseShield shield)
        {
            return HeroRejection.ExecutionFailed;
        }
        var phase = this.shieldPhases[data.Slot];
        if (!phase.CanTransition(data.Phase, nowMs))
        {
            return HeroRejection.InvalidRequest;
        }
        if (!TryExecuteShieldPhase(shield, data.Phase, elapsedMs))
        {
            return HeroRejection.ExecutionFailed;
        }
        phase.Commit(data.Phase, nowMs);
        return HeroRejection.None;
    }

    private static bool TryExecuteShieldPhase(BaseShield shield, ShieldIntentKind phase, double elapsedMs)
    {
        var skill = shield.get_curSkill();
        switch (phase)
        {
            case ShieldIntentKind.HoldStart:
                if (skill?.prepare(null) != true)
                {
                    shield.onShieldChargeStart();
                }
                return true;
            case ShieldIntentKind.HoldEnd:
                if (skill?.chargeF > 0)
                {
                    skill.interrupt();
                }
                else
                {
                    shield.onShieldReleased();
                }
                return true;
            case ShieldIntentKind.ParryStart:
                var frames = shield.totalParryDurationS * 60.0;
                var elapsedFrames = Math.Max(0, elapsedMs) * 0.06;
                if (frames > 0 && elapsedFrames >= frames)
                {
                    return false;
                }
                if (elapsedFrames > 0 && Game.Class.ME != null)
                {
                    shield.startTimeF = Game.Class.ME.ftime - elapsedFrames;
                }
                shield.startParry();
                return true;
            case ShieldIntentKind.ParryEnd:
                shield.onShieldEndParry();
                return true;
            default:
                return false;
        }
    }

    public void RegisterExecution(string itemId, Func<Weapon, WeaponExecuteData, HeroRejection> execute)
        => this.executionOverrides.Register(itemId, execute);

    public HeroRejection Execute(WeaponExecuteData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (this.executionOverrides.IsClosed || !ReferenceEquals(this.hero.weaponsManager, this))
        {
            return HeroRejection.GhostUnavailable;
        }

        var rejection = HeroSyncNative.ResolveWeapon(this.hero, data.Slot, data.ItemPermanentId, out var weapon);
        if (rejection != HeroRejection.None)
        {
            return rejection;
        }

        if (!HeroSyncNative.HasCycle(weapon!, data.Cycle))
        {
            return HeroRejection.InvalidRequest;
        }

        var execute = this.executionOverrides.Resolve(ItemCodec.GetItemId(weapon!.item), ExecuteDefault);
        return execute(weapon, data);
    }

    internal void CloseSynchronization() => this.executionOverrides.Close();

    public override void dispose()
    {
        if (this.nativeDisposed)
        {
            return;
        }
        this.nativeDisposed = true;
        this.CloseSynchronization();
        base.dispose();
    }

    private static HeroRejection ExecuteDefault(Weapon weapon, WeaponExecuteData data)
    {
        _ = weapon.set_cycle(data.Cycle);
        var candidates = WeaponHitFallback.Capture(weapon, weapon.owner);
        weapon._executeImpl(1.0);
        WeaponHitFallback.HitEligibleMobs(weapon, candidates);
        return HeroRejection.None;
    }

    public sealed class IHxData { }
    IHxData IHxbitSerializable<IHxData>.GetData() => new();
    void IHxbitSerializable<IHxData>.SetData(IHxData data) { }
}
