namespace DeadCellsMultiplayerX.Client.Presentation.Combat;

using dc;
using dc.en;
using dc.tool.atk;
using DeadCellsMultiplayerX.Client.Overrides.ActiveSkills;
using DeadCellsMultiplayerX.Client.Overrides.Weapons;

internal static class ClientHeroPresentation
{
    public static bool IsSource(AttackData? attack) => attack != null
        && (IsOwner(attack.sourceWeapon?.owner) || IsOwner(attack.source) || IsOwner(attack.carrier));

    private static bool IsOwner(Entity? entity)
    {
        for (var depth = 0; entity != null && depth < 32; depth++)
        {
            if (entity is Hero hero && (hero.weaponsManager is ClientWeaponsManager
                || hero.activeSkillsManager is ClientActiveSkillsManager))
            {
                return true;
            }
            entity = entity.parent;
        }
        return false;
    }
}
