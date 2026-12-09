namespace DeadCellsMultiplayerX.Contracts.HeroMessages;

public static class HeroMessageIds
{
    public const uint WeaponExecute = 0x1001;
    public const uint SkillUse = 0x1002;
    public const uint ShieldControl = 0x1003;
    public const uint BowRelease = 0x1004;
    public const uint GoldNuggetRequest = 0x1007;
    public const uint ItemDropPickup = 0x1008;
    public const uint HeroActionCancelled = 0x1009;
    public const uint MobAttackResult = 0x100A;
    public const uint MobKillReport = 0x100B;
    public const uint MobDamageReport = 0x100C;
    public const uint DoorStateReport = 0x100D;
    public const uint ObservedMobAttack = 0x2007;

    public const uint CommandResult = 0x2001;
    public const uint WeaponExecuted = 0x2002;
    public const uint ShieldControlled = 0x2004;
    public const uint BowReleased = 0x2006;
    public const uint VisualEffect = 0x2008;
}
