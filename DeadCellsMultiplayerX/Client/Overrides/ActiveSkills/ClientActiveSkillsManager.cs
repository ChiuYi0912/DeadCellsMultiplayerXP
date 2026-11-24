namespace DeadCellsMultiplayerX.Client.Overrides.ActiveSkills;

using dc.en;
using dc.tool.hero;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Engine.Overrides;
using DeadCellsMultiplayerX.Engine.Overrides.ActiveSkills;

internal sealed class ClientActiveSkillsManager(Hero hero) : MultiplayerActiveSkillsManager(hero)
{
    private readonly ItemSyncOverrides<Func<HeroActiveSkill, SkillUsedData, bool>> executionOverrides = new();
    private bool nativeDisposed;

    public void RegisterExecution(string itemId, Func<HeroActiveSkill, SkillUsedData, bool> execute)
        => this.executionOverrides.Register(itemId, execute);

    public bool Present(SkillUsedData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (this.executionOverrides.IsClosed || !ReferenceEquals(this.hero.activeSkillsManager, this)
            || data.Item == null || data.State == null)
        {
            return false;
        }

        if (!HeroSyncNative.TryApplyExecutionState(this.hero, data.State) || this.executionOverrides.IsClosed
            || !ReferenceEquals(this.hero.activeSkillsManager, this))
        {
            return false;
        }

        if (HeroSyncNative.ResolveSkill(this.hero, data.Slot, data.Item.PermanentId, out var skill) != HeroRejection.None)
        {
            return false;
        }

        var item = this.hero.inventory.getActiveOn(data.Slot);
        if (!HeroSyncNative.MatchesIdentity(item, data.Item))
        {
            return false;
        }

        var execute = this.executionOverrides.Resolve(ItemCodec.GetItemId(item), this.ExecuteDefault);
        using var scope = HitPresentationScope.Begin();
        return execute(skill!, data);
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

    private bool ExecuteDefault(HeroActiveSkill skill, SkillUsedData data)
    {
        var item = this.hero.inventory.getActiveOn(data.Slot);
        skill.useActiveItem(item);
        var itemData = item._itemData;
        switch (itemData.group)
        {
            case 0:
                this.spawnDeployedTrapSkill(data.Slot, item, itemData);
                break;
            case 1:
                this.spawnGrenadeSkill(item, itemData);
                break;
            case 2:
                return true;
            case 3:
                if (itemData.props.mob != null)
                {
                    return true;
                }
                _ = this.spawnPowerSkill(data.Slot, item, itemData);
                break;
            default:
                return false;
        }

        HeroSyncNative.RestoreHudIcon(data.Slot);
        return true;
    }
}
