namespace DeadCellsMultiplayerX.Engine.Adapters.Mobs.Behavior;

using dc.en;
using dc.tool.skill;
using DeadCellsMultiplayerX.Engine.Adapters.Snapshots;

internal static class NativeMobSkill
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
            OldMobSkill? skill = AffectCodec.ToObject<OldMobSkill>(skills.getDyn(index));
            if (skill != null && skill.id.ToString() == skillId)
            {
                return skill;
            }
        }
        return null;
    }
}
