namespace DeadCellsMultiplayerX.Server.World.Heroes;

using System.Diagnostics.CodeAnalysis;
using dc;
using dc.en.hero;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Engine.Adapters.Heroes;
using DeadCellsMultiplayerX.Engine.Adapters.Snapshots;
using DeadCellsMultiplayerX.Engine.Utilities;
using DeadCellsMultiplayerX.Server.Overrides.ActiveSkills;
using DeadCellsMultiplayerX.Server.Overrides.Weapons;
using DeadCellsMultiplayerX.Server.World.Heroes.Replication;
using DeadCellsMultiplayerX.Simulation.Actions;

/// <summary>One client's server-side Hero, equipment, command ledger and synchronized state.</summary>
internal sealed class ServerHero : IDisposable
{
    private const int ServerLife = 1_000_000;
    private bool disposed;
    private bool heroReleased;
    private uint? appliedSpawnVersion;

    internal ServerHero(Game game, Level level, string ownerGuid, int cx, int cy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerGuid);
        this.OwnerGuid = ownerGuid;
        this.InitializeHero(game, level, cx, cy);
    }

    public string OwnerGuid { get; }
    public Beheaded Hero { get; private set; }
    public Entity Entity => this.Hero;
    public HeroInventory Inventory { get; private set; }
    public ServerWeaponsManager Weapons => (ServerWeaponsManager)this.Hero.weaponsManager;
    public ServerActiveSkillsManager Skills => (ServerActiveSkillsManager)this.Hero.activeSkillsManager;
    public HeroLoadoutMirror Loadout { get; } = new();
    public CommandLedger Commands { get; } = new();
    public bool IsAlive => !this.disposed && !this.heroReleased && !this.Hero.destroyed;
    public Level? Level { get; private set; }
    public LevelKey LevelKey { get; private set; }
    public int Life { get; private set; }
    public int MaxLife { get; private set; }
    public bool IsDead { get; private set; }
    public bool CombatEnabled { get; private set; }
    public long LastStateMs { get; private set; }

    public bool NeedsSpawn(uint version) => this.appliedSpawnVersion != version;
    public void MarkSpawnApplied(uint version) => this.appliedSpawnVersion = version;

    public bool MatchesLevel(Level level)
        => this.IsAlive && ReferenceEquals(this.Hero._level, level)
            && LevelUtils.Matches(level, this.LevelKey);

    /// <summary>Replace the native body on a sub-level change while retaining command identity.</summary>
    internal void ChangeLevel(Game game, Level level, int cx, int cy)
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);
        this.ReleaseHero();
        ObjectDisposedException.ThrowIf(this.disposed, this);
        this.Level = null;
        this.CombatEnabled = false;
        this.appliedSpawnVersion = null;
        this.InitializeHero(game, level, cx, cy);
    }

    public void SetServerVitals()
    {
        this.Hero.maxLife = ServerLife;
        this.Hero.life = ServerLife;
    }

    public void SetTransform(int cx, int cy, double xr, double yr, int dir, double dx, double dy)
    {
        this.Hero.setPosCase(cx, cy, xr, yr);
        this.Hero.dir = dir;
        this.Hero.dx = dx;
        this.Hero.dy = dy;
    }

    public void SetTiers(int brutality, int survival, int tactic)
    {
        this.Hero.setBrutalityTier(brutality);
        this.Hero.setSurvivalTier(survival);
        this.Hero.setTacticTier(tactic);
    }

    public void SyncLevel()
    {
        this.Level = this.Hero._level;
        this.LevelKey = LevelUtils.KeyOf(this.Level);
    }

    public void SetCombatEnabled(bool enabled)
    {
        if (!this.IsAlive)
        {
            return;
        }
        if (enabled)
        {
            this.Hero.ignoreDetection = false;
            this.Hero.visible = true;
            this.Hero.spr.visible = true;
        }
        if (this.Hero._targetable != enabled)
        {
            _ = this.Hero.set_targetable(enabled);
        }
        if (enabled)
        {
            this.EnsureTeamMember();
        }
    }

    private void EnsureTeamMember()
    {
        var team = this.Hero._team;
        if (team?.members == null)
        {
            return;
        }
        for (var i = 0; i < team.members.length; i++)
        {
            if (ReferenceEquals(AffectCodec.ToObject<Entity>(team.members.getDyn(i)), this.Hero))
            {
                return;
            }
        }
        team.addMember(this.Hero);
    }

    public void UpdateCombat(Level level, int life, int maxLife, bool isDead, bool combatEnabled, long nowMs)
    {
        this.Level = level;
        this.Life = life;
        this.MaxLife = maxLife;
        this.IsDead = isDead;
        this.CombatEnabled = combatEnabled;
        this.LastStateMs = nowMs;
    }

    public void DisableCombat()
    {
        this.CombatEnabled = false;
        this.SetCombatEnabled(false);
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }
        this.disposed = true;
        try
        {
            this.ReleaseHero();
        }
        finally
        {
            this.Level = null;
            this.CombatEnabled = false;
        }
    }

    private void ReleaseHero()
    {
        if (this.heroReleased)
        {
            return;
        }
        this.heroReleased = true;
        try
        {
            this.Weapons.CloseSynchronization();
            this.Weapons.killEntities();
        }
        finally
        {
            try
            {
                this.Skills.CloseSynchronization();
                this.Skills.killEntities();
            }
            finally
            {
                HeroProxyFactory.DisposeServer(this.Hero);
            }
        }
    }

    [MemberNotNull(nameof(Hero), nameof(Inventory))]
    private void InitializeHero(Game game, Level level, int cx, int cy)
    {
        var hero = new Beheaded(game);
        try
        {
            hero.weaponsManager = new ServerWeaponsManager(hero);
            hero.activeSkillsManager = new ServerActiveSkillsManager(hero);
            hero._targetable = false;
            // wakeup also registers level/team ownership and opponent signals.
            hero.wakeup(level, cx, cy);
            hero.setHeadDepth(Const.Class.DP_ROOM_MAIN_HERO);
            hero.life = ServerLife;
            hero.maxLife = ServerLife;
            hero.visible = true;
            hero.spr.visible = true;
            _ = hero.set_targetable(false);
            _ = level.savedEntities?.remove(hero);

            var inventory = new HeroInventory(hero);
            var levelKey = LevelUtils.KeyOf(level);
            ObjectDisposedException.ThrowIf(this.disposed, this);
            this.Hero = hero;
            this.Inventory = inventory;
            this.Level = level;
            this.LevelKey = levelKey;
            this.heroReleased = false;
        }
        catch (Exception initializationError)
        {
            try
            {
                HeroProxyFactory.DisposeServer(hero);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException(initializationError, cleanupError);
            }
            throw;
        }
    }
}
