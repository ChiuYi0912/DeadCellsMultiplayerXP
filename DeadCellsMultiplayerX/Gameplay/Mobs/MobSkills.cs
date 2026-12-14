namespace DeadCellsMultiplayerX.Gameplay.Mobs;

using dc.en;
using dc.tool.skill;
using DeadCellsMultiplayerX.Engine;

internal static class MobSkills
{
    public static OldMobSkill? Find(Mob mob, string skillId)
    {
        var skills = mob.oldSkills;
        if (skills == null)
        {
            return null;
        }

        for (var index = 0; index < skills.length; index++)
        {
            OldMobSkill? skill = HashlinkValues.ToObject<OldMobSkill>(skills.getDyn(index));
            var hasSkillAndToStringMatchesSkillId = skill != null && skill.id.ToString() == skillId;
            if (hasSkillAndToStringMatchesSkillId)
            {
                return skill;
            }
        }
        return null;
    }
}
