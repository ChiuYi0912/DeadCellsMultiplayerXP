namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

using DeadCellsMultiplayerX.Client.Presentation.Combat;
using DeadCellsMultiplayerX.Client.World.Mobs.Behavior;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using dc.en.inter;
using dc.en;
using dc.pr;
using dc.tool.skill;
using dc;

internal sealed class GuestMobHookAdapter(IGuestMobHookHost host)
{
    private readonly IGuestMobHookHost host = host;

    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_Mob.aiLocked += this.Hook_Mob_aiLocked,
            () => Hook_Mob.aiLocked -= this.Hook_Mob_aiLocked);

        group.Subscribe(
            () => Hook_Mob.onDie += this.Hook_Mob_onDie,
            () => Hook_Mob.onDie -= this.Hook_Mob_onDie);

        group.Subscribe(
            () => Hook_Mob.canUpdate += Hook_Mob_canUpdate,
            () => Hook_Mob.canUpdate -= Hook_Mob_canUpdate);

        group.Subscribe(
            () => Hook_Mob.fixedUpdate += this.Hook_Mob_fixedUpdate,
            () => Hook_Mob.fixedUpdate -= this.Hook_Mob_fixedUpdate);

        group.Subscribe(
            () => Hook_Mob.moveBlocked += Hook_Mob_moveBlocked,
            () => Hook_Mob.moveBlocked -= Hook_Mob_moveBlocked);

        group.Subscribe(
            () => Hook_Mob.initSkills += this.Hook_Mob_initSkills,
            () => Hook_Mob.initSkills -= this.Hook_Mob_initSkills);

        group.Subscribe(
            () => Hook_Level.attachMobs += Hook_Level_attachMobs,
            () => Hook_Level.attachMobs -= Hook_Level_attachMobs);

        group.Subscribe(
            () => Hook_OldMobSkill.update += Hook_OldMobSkill_update,
            () => Hook_OldMobSkill.update -= Hook_OldMobSkill_update);

        group.Subscribe(
            () => Hook_OldSkill.interrupt += Hook_OldSkill_interrupt,
            () => Hook_OldSkill.interrupt -= Hook_OldSkill_interrupt);

        group.Subscribe(
            () => Hook_OldSkill.isReady += Hook_OldSkill_isReady,
            () => Hook_OldSkill.isReady -= Hook_OldSkill_isReady);
    }
    private void Hook_Mob_initSkills(Hook_Mob.orig_initSkills orig, Mob self)
    {
        orig(self);

        this.host.MobModifiers?.DispatchInitSkills(
            self, self.oldSkills, self.skills, this.host.SyncedTimeMs);
    }

    private static void Hook_Level_attachMobs(Hook_Level.orig_attachMobs _, Level self)
    {
        var map = self.map;
        var rooms = map.rooms;
        var colls = map.collisions;
        var spots = map.fastSpots;
        var wid = map.wid;
        var hei = map.hei;
        var collLen = colls.length;
        var spotLen = spots.length;

        var nbTotal = self.nbTotalMobs;

        for (var ri = 0; ri < rooms.length; ri++)
        {
            var room = (dc.level.Room)rooms.getDyn(ri);
            var mobs = room.mobs;
            var mobCount = mobs.length;

            for (var mi = 0; mi < mobCount; mi++)
            {
                var mob = (dc.level.Mob)mobs.getDyn(mi);
                var cx = mob.cx;
                var cy = mob.cy;

                if ((uint)cx >= (uint)wid || (uint)cy >= (uint)hei)
                {
                    continue;
                }

                var idx = cx + (cy * wid);
                int coll = idx < collLen
                         ? colls.getDyn(idx)
                         : 0;
                if ((coll & 1) != 0)
                {
                    continue;
                }

                var bp = Data.Class.mob.byId.get(mob.kind);

                if ((bp.genTags & (1 << 4)) == 0)
                {
                    if (idx >= spotLen)
                    {
                        continue;
                    }

                    var sf = (dc.level.SpotFlags)spots.getDyn(idx);
                    if (sf == null || (sf.high & (1 << 11)) == 0)
                    {
                        continue;
                    }
                }

                if (mob.inShrine)
                {
                    new EliteShrine(self, cx, cy, mob).init();
                }
                else if (mob.inStone)
                {
                    if (self.atManager != null)
                    {
                        new ATStatue(self, cx, cy, mob).init();
                    }
                    else
                    {
                        new MobStatue(self, cx, cy, mob).init();
                    }
                }
                else if (mob.inEgg)
                {
                    new WallEgg(self, cx, cy, mob).init();
                }

                if (mob.kind.ToString() != "BlackBoilerRoom")
                {
                    nbTotal++;
                }
            }
        }

        self.nbTotalMobs = nbTotal;
    }

    private static void Hook_OldSkill_interrupt(Hook_OldSkill.orig_interrupt orig, OldSkill self)
    {
        if (self is not OldMobSkill)
        {
            orig(self);
        }
    }

    private static bool Hook_OldSkill_isReady(Hook_OldSkill.orig_isReady _, OldSkill __) => true;

    private static void Hook_OldMobSkill_update(Hook_OldMobSkill.orig_update _, OldMobSkill self) => self.MobSkillUpdate();

    private static bool Hook_Mob_moveBlocked(Hook_Mob.orig_moveBlocked _, Mob __) => false;

    private void Hook_Mob_fixedUpdate(Hook_Mob.orig_fixedUpdate orig, Mob self)
    {
        orig(self);

        this.host.MobModifiers?.OnMobFixedUpdate(self, this.host.SyncedTimeMs);
    }

    private static bool Hook_Mob_canUpdate(Hook_Mob.orig_canUpdate _, Mob __) => true;

    private bool Hook_Mob_aiLocked(Hook_Mob.orig_aiLocked _, Mob self) => this.host.MobModifiers?.DispatchAiLocked(
            self, this.host.SyncedTimeMs) ?? true;

    private void Hook_Mob_onDie(Hook_Mob.orig_onDie orig, Mob self)
    {
        if (this.host.Combat.IsNativeDeathAllowed(self))
        {
            orig(self);
            return;
        }

        if (this.host.IsRemoteMob(self) || this.host.IsDeathSuppressed(self))
        {
            return;
        }

        orig(self);
    }
}
