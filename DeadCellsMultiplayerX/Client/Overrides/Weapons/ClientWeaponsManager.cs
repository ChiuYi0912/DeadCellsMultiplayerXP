namespace DeadCellsMultiplayerX.Client.Overrides.Weapons;

using dc.en;
using dc.tool;
using dc.tool.weap;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Engine.Overrides;
using DeadCellsMultiplayerX.Engine.Overrides.Weapons;
using ModCore.Storage;


internal sealed class ClientWeaponsManager(Hero hero) : MultiplayerWeaponsManager(hero),
IHxbitSerializable<ClientWeaponsManager.IHxData>
{
    private readonly ItemSyncOverrides<Func<Weapon, WeaponExecutedData, bool>> executionOverrides = new();
    private bool nativeDisposed;

    public void RegisterExecution(string itemId, Func<Weapon, WeaponExecutedData, bool> execute)
        => this.executionOverrides.Register(itemId, execute);

    public bool Present(BowReleasedData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (this.executionOverrides.IsClosed || !ReferenceEquals(this.hero.weaponsManager, this)
            || data.Item == null || data.State == null)
        {
            return false;
        }
        if (!HeroSyncNative.TryApplyExecutionState(this.hero, data.State) || this.executionOverrides.IsClosed
            || !ReferenceEquals(this.hero.weaponsManager, this))
        {
            return false;
        }
        var rejection = HeroSyncNative.ResolveWeapon(this.hero, data.Slot, data.Item.PermanentId, out var weapon);
        if (rejection != HeroRejection.None || weapon is not BaseBow bow
            || !HeroSyncNative.MatchesIdentity(bow.item, data.Item)
            || !BowReleaseState.TryRestore(bow, data.Cycle, data.ChargeFrames))
        {
            return false;
        }
        using var scope = HitPresentationScope.Begin();
        bow.dynamicChargeExecute();
        return true;
    }

    public bool Present(WeaponExecutedData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (this.executionOverrides.IsClosed || !ReferenceEquals(this.hero.weaponsManager, this)
            || data.Item == null || data.State == null)
        {
            return false;
        }

        if (!HeroSyncNative.TryApplyExecutionState(this.hero, data.State) || this.executionOverrides.IsClosed
            || !ReferenceEquals(this.hero.weaponsManager, this))
        {
            return false;
        }

        var rejection = HeroSyncNative.ResolveWeapon(this.hero, data.Slot, data.Item.PermanentId, out var weapon);
        if (rejection != HeroRejection.None || !HeroSyncNative.HasCycle(weapon!, data.Cycle)
            || !HeroSyncNative.MatchesIdentity(weapon!.item, data.Item))
        {
            return false;
        }

        var execute = this.executionOverrides.Resolve(ItemCodec.GetItemId(weapon.item), ExecuteDefault);

        using var scope = HitPresentationScope.Begin();
        return execute(weapon, data);
    }

    // 原生 Hero.dispose 可能直接调用基类；代理退出时显式关闭同步入口。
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

    private static bool ExecuteDefault(Weapon weapon, WeaponExecutedData data)
    {
        _ = weapon.set_cycle(data.Cycle);
        var candidates = WeaponHitFallback.Capture(weapon, weapon.owner);
        weapon._executeImpl(1.0);
        WeaponHitFallback.Apply(weapon, candidates);
        return true;
    }

    public sealed class IHxData { }
    IHxData IHxbitSerializable<IHxData>.GetData() => new();
    void IHxbitSerializable<IHxData>.SetData(IHxData data) { }
}
