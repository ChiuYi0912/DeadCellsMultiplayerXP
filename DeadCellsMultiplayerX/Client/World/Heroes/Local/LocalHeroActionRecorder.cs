namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using dc.en;
using dc.tool;
using dc.tool.hero;
using dc.tool.hero.weap;
using dc.tool.weap;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine.Utilities;
using DeadCellsMultiplayerX.Networking.HeroMessages;

internal sealed class LocalHeroActionRecorder(GuestGameSession session) : IDisposable
{
    private void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_HeroActiveSkillsManager.onActiveSkill += this.Hook_HeroActiveSkillsManager_onActiveSkill,
            () => Hook_HeroActiveSkillsManager.onActiveSkill -= this.Hook_HeroActiveSkillsManager_onActiveSkill);
        group.Subscribe(
            () => Hook_BeheadedWeaponsManager.onWeaponExecute += this.Hook_BeheadedWeaponsManager_onWeaponExecute,
            () => Hook_BeheadedWeaponsManager.onWeaponExecute -= this.Hook_BeheadedWeaponsManager_onWeaponExecute);
        group.Subscribe(
            () => Hook_BaseBow.dynamicChargeExecute += this.Hook_BaseBow_dynamicChargeExecute,
            () => Hook_BaseBow.dynamicChargeExecute -= this.Hook_BaseBow_dynamicChargeExecute);
        group.Subscribe(
            () => Hook_BaseShield.onShieldChargeStart += this.Hook_BaseShield_onShieldChargeStart,
            () => Hook_BaseShield.onShieldChargeStart -= this.Hook_BaseShield_onShieldChargeStart);
        group.Subscribe(
            () => Hook_BaseShield.onShieldReleased += this.Hook_BaseShield_onShieldReleased,
            () => Hook_BaseShield.onShieldReleased -= this.Hook_BaseShield_onShieldReleased);
        group.Subscribe(
            () => Hook_BaseShield.startParry += this.Hook_BaseShield_startParry,
            () => Hook_BaseShield.startParry -= this.Hook_BaseShield_startParry);
        group.Subscribe(
            () => Hook_BaseShield.onShieldEndParry += this.Hook_BaseShield_onShieldEndParry,
            () => Hook_BaseShield.onShieldEndParry -= this.Hook_BaseShield_onShieldEndParry);

    }

    private readonly GuestGameSession session = session ?? throw new ArgumentNullException(nameof(session));
    private readonly Dictionary<BaseShield, ShieldState> shields = [with(ReferenceEqualityComparer.Instance)];
    private readonly HookGroup hooks = new();
    private bool initialized;
    private bool disposed;
    private int generation;
    private BaseBow? releasingBow;

    private sealed class ShieldState
    {
        public bool Holding { get; set; }
        public bool Parrying { get; set; }
    }

    internal HeroCommandQueue Commands { get; } = new();

    public void Init()
    {
        ObjectDisposedException.ThrowIf(this.disposed || this.session.IsDisposed, this);
        if (this.initialized)
        {
            return;
        }
        this.initialized = true;
        this.RegisterHooks(this.hooks);
    }

    internal void ObserveEpoch(int epoch)
    {
        if (!this.disposed && this.Commands.ObserveEpoch(epoch))
        {
            this.generation++;
            this.shields.Clear();
        }
    }

    internal void OnHeroInitialized(Hero hero)
    {
        if (!this.disposed && ReferenceEquals(hero, GuestGameSession.Game?.hero))
        {
            this.generation++;
            this.shields.Clear();
        }
    }

    private void Hook_HeroActiveSkillsManager_onActiveSkill(Hook_HeroActiveSkillsManager.orig_onActiveSkill orig,
        HeroActiveSkillsManager self, int id, double ratio)
    {
        var hero = self.hero;
        var local = ReferenceEquals(hero, GuestGameSession.Game?.hero);
        var item = local && id is >= 0 and <= 1 ? hero?.inventory?.getActiveOn(id) : null;
        var permanentId = item?.permanentId ?? 0;
        orig(self, id, ratio);
        if (local && hero != null && item != null)
        {
            _ = this.RecordCommand(hero, new SkillUseData { Slot = id, ItemPermanentId = permanentId });
        }
    }

    private void Hook_BeheadedWeaponsManager_onWeaponExecute(Hook_BeheadedWeaponsManager.orig_onWeaponExecute orig,
        BeheadedWeaponsManager self, Weapon weapon)
    {
        // BaseBow.dynamicChargeExecute -> Weapon.onExecute 也会通知管理器；由外层统一记录。
        if (ReferenceEquals(weapon, this.releasingBow))
        {
            orig(self, weapon);
            return;
        }
        var hero = self?.hero;
        var local = hero != null && ReferenceEquals(hero, GuestGameSession.Game?.hero);
        var item = local ? weapon?.item : null;
        var slot = item?.posID ?? -1;
        if (!local || hero == null || weapon == null || item == null || slot is < 0 or > 1)
        {
            orig(self, weapon);
            return;
        }
        // Native execution may advance the cycle or trigger nested actions/epoch changes.
        var cycle = weapon.get_cycle();
        var permanentId = item.permanentId;
        orig(self, weapon);
        _ = this.RecordCommand(hero, new WeaponExecuteData { Slot = slot, ItemPermanentId = permanentId, Cycle = cycle });
    }

    private void Hook_BaseShield_onShieldChargeStart(Hook_BaseShield.orig_onShieldChargeStart orig, BaseShield self)
    {
        orig(self);
        this.RecordShield(self, ShieldIntentKind.HoldStart);
    }

    private void Hook_BaseBow_dynamicChargeExecute(Hook_BaseBow.orig_dynamicChargeExecute orig, BaseBow self)
    {
        var hero = self.owner;
        if (hero == null || !ReferenceEquals(hero, GuestGameSession.Game?.hero)
            || self.item is not { } item || item.posID is < 0 or > 1)
        {
            orig(self);
            return;
        }
        var data = new BowReleaseData
        {
            Slot = item.posID,
            ItemPermanentId = item.permanentId,
            Cycle = self.get_cycle(),
            ChargeFrames = self.bowChargeF,
        };
        var generation = this.generation;
        var world = this.session.ClientWorld;
        var level = hero._level;
        var previous = this.releasingBow;
        this.releasingBow = self;
        try
        {
            orig(self);
        }
        finally
        {
            this.releasingBow = previous;
        }
        if (generation == this.generation && ReferenceEquals(world, this.session.ClientWorld)
            && ReferenceEquals(level, hero._level))
        {
            _ = this.RecordCommand(hero, data);
        }
    }

    private void Hook_BaseShield_onShieldReleased(Hook_BaseShield.orig_onShieldReleased orig, BaseShield self)
    {
        orig(self);
        this.RecordShield(self, ShieldIntentKind.HoldEnd);
    }

    private void Hook_BaseShield_startParry(Hook_BaseShield.orig_startParry orig, BaseShield self)
    {
        orig(self);
        this.RecordShield(self, ShieldIntentKind.ParryStart);
    }

    private void Hook_BaseShield_onShieldEndParry(Hook_BaseShield.orig_onShieldEndParry orig, BaseShield self)
    {
        orig(self);
        this.RecordShield(self, ShieldIntentKind.ParryEnd);
    }

    private void RecordShield(BaseShield shield, ShieldIntentKind phase)
    {
        var hero = GuestGameSession.Game?.hero;
        if (this.disposed || !this.session.CanRecordActions || shield == null || shield.destroyed
            || hero == null || !ReferenceEquals(shield.owner, hero)
            || shield.item == null || shield.item.posID is < 0 or > 1)
        {
            return;
        }
        if (!this.shields.TryGetValue(shield, out var state))
        {
            this.shields.Add(shield, state = new ShieldState());
        }
        if ((phase == ShieldIntentKind.HoldStart && state.Holding)
            || (phase == ShieldIntentKind.ParryStart && state.Parrying)
            || (phase == ShieldIntentKind.ParryEnd && !state.Parrying))
        {
            return;
        }
        if (!this.RecordCommand(hero, new ShieldControlData
        { Slot = shield.item.posID, ItemPermanentId = shield.item.permanentId, Phase = phase }))
        {
            return;
        }

        // Only accepted commands advance deduplication. HoldEnd intentionally remains repeatable.
        switch (phase)
        {
            case ShieldIntentKind.HoldStart:
                state.Holding = true;
                break;
            case ShieldIntentKind.HoldEnd:
                state.Holding = false;
                break;
            case ShieldIntentKind.ParryStart:
                state.Parrying = true;
                break;
            case ShieldIntentKind.ParryEnd:
                state.Parrying = false;
                break;
            default:
                break;
        }
    }

    internal bool RecordCommand<TData>(Hero hero, TData data) where TData : class
    {
        var world = this.session.ClientWorld;
        if (!this.CanRecord(hero) || world == null || world.Epoch < 0)
        {
            return false;
        }
        var epoch = world.Epoch;
        var current = this.generation;
        var level = hero._level;
        var levelId = level?.map?.id?.ToString() ?? string.Empty;
        var subLevel = level?.GetSubLevelIndex() ?? -1;
        // Native state reads can re-enter game code. Do not publish into a replaced world/hero.
        if (!this.CanRecord(hero) || this.generation != current || !ReferenceEquals(level, hero._level)
            || !ReferenceEquals(world, this.session.ClientWorld) || world.Epoch != epoch)
        {
            return false;
        }
        var (typeId, payload) = HeroMessageProtocol.Codec.Encode(data, HeroMessageDirection.ClientToServer);
        this.Commands.Enqueue(new HeroCommandMessage
        {
            Epoch = epoch,
            CommandId = this.Commands.NextCommandId(),
            TypeId = typeId,
            Payload = payload,
            ClientTimeMs = this.session.SyncedTimeMs,
            LevelId = levelId,
            SubLevelIndex = subLevel,
        });
        return true;
    }

    private bool CanRecord(Hero hero) => !this.disposed && this.session.CanRecordActions
        && !hero.destroyed && ReferenceEquals(hero, GuestGameSession.Game?.hero);

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }
        this.disposed = true;
        this.generation++;
        this.hooks.Dispose();
        this.Commands.Clear();
        this.shields.Clear();
    }
}
