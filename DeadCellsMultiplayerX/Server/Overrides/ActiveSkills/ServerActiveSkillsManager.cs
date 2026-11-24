namespace DeadCellsMultiplayerX.Server.Overrides.ActiveSkills;

using dc.en;
using dc.tool.hero;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Adapters.Items;
using DeadCellsMultiplayerX.Engine.Overrides;
using DeadCellsMultiplayerX.Engine.Overrides.ActiveSkills;

internal sealed class ServerActiveSkillsManager(Hero hero) : MultiplayerActiveSkillsManager(hero)
{
    private readonly ItemSyncOverrides<Func<HeroActiveSkill, SkillUseData, HeroRejection>> executionOverrides = new();
    private bool nativeDisposed;

    public void RegisterExecution(string itemId, Func<HeroActiveSkill, SkillUseData, HeroRejection> execute)
        => this.executionOverrides.Register(itemId, execute);

    public HeroRejection Execute(SkillUseData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (this.executionOverrides.IsClosed || !ReferenceEquals(this.hero.activeSkillsManager, this))
        {
            return HeroRejection.GhostUnavailable;
        }

        var rejection = HeroSyncNative.ResolveSkill(this.hero, data.Slot, data.ItemPermanentId, out var skill);
        if (rejection != HeroRejection.None)
        {
            return rejection;
        }

        var item = this.hero.inventory.getActiveOn(data.Slot);
        var execute = this.executionOverrides.Resolve(ItemCodec.GetItemId(item), this.ExecuteDefault);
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

    private HeroRejection ExecuteDefault(HeroActiveSkill skill, SkillUseData data)
    {
        if (skill.skill?.isReady() != true)
        {
            return HeroRejection.NotReady;
        }

        this.onActiveSkill(data.Slot, 1.0);
        HeroSyncNative.RestoreHudIcon(data.Slot);
        return HeroRejection.None;
    }
}
