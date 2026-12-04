namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

using dc;
using dc.en;
using dc.en.inter;
using dc.pr;
using dc.tool.skill;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Death;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using DeadCellsMultiplayerX.Foundation.Lifecycle;
using ModCore.Events;

internal sealed class GuestMobHookAdapter(IGuestMobHookHost host) : ScopedEventReceiver, IOnMobDeathRequested
{
    private readonly IGuestMobHookHost host = host;

    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_Mob.aiLocked += this.Hook_Mob_aiLocked,
            () => Hook_Mob.aiLocked -= this.Hook_Mob_aiLocked);

        group.Subscribe(
            () => Hook_Mob.canUpdate += this.Hook_Mob_canUpdate,
            () => Hook_Mob.canUpdate -= this.Hook_Mob_canUpdate);

        group.Subscribe(
            () => Hook_Mob.fixedUpdate += this.Hook_Mob_fixedUpdate,
            () => Hook_Mob.fixedUpdate -= this.Hook_Mob_fixedUpdate);

        group.Subscribe(
            () => Hook_Mob.moveBlocked += this.Hook_Mob_moveBlocked,
            () => Hook_Mob.moveBlocked -= this.Hook_Mob_moveBlocked);

        group.Subscribe(
            () => Hook_Mob.initSkills += this.Hook_Mob_initSkills,
            () => Hook_Mob.initSkills -= this.Hook_Mob_initSkills);

        group.Subscribe(
            () => Hook_Level.attachMobs += Hook_Level_attachMobs,
            () => Hook_Level.attachMobs -= Hook_Level_attachMobs);

        group.Subscribe(
            () => Hook_OldMobSkill.update += this.Hook_OldMobSkill_update,
            () => Hook_OldMobSkill.update -= this.Hook_OldMobSkill_update);

        group.Subscribe(
            () => Hook_OldSkill.isReady += this.Hook_OldSkill_isReady,
            () => Hook_OldSkill.isReady -= this.Hook_OldSkill_isReady);
        group.Subscribe(
            () => Hook_OldSkill.prepare += this.Hook_OldSkill_prepare,
            () => Hook_OldSkill.prepare -= this.Hook_OldSkill_prepare);
    }
    private void Hook_Mob_initSkills(Hook_Mob.orig_initSkills orig, Mob self)
    {
        orig(self);

        this.host.MobModifiers?.DispatchInitSkills(self, self.oldSkills, self.skills, this.host.SyncedTimeMs);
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

    EventResult<bool> IOnMobDeathRequested.ShouldSuppressMobDeath(Mob mob)
        => this.host.IsDeathSuppressed(mob) ? new(true) : default;

    private void Hook_Mob_fixedUpdate(Hook_Mob.orig_fixedUpdate orig, Mob self)
    {
        orig(self);

        this.host.MobModifiers?.OnMobFixedUpdate(self, this.host.SyncedTimeMs);
    }

    private bool Hook_Mob_canUpdate(Hook_Mob.orig_canUpdate orig, Mob self)
        => this.host.IsReplicatedMob(self) || orig(self);

    private bool Hook_Mob_aiLocked(Hook_Mob.orig_aiLocked orig, Mob self)
        => this.host.IsReplicatedMob(self)
            ? this.host.MobModifiers?.DispatchAiLocked(self, this.host.SyncedTimeMs) ?? true
            : orig(self);

    private bool Hook_OldSkill_isReady(Hook_OldSkill.orig_isReady orig, OldSkill self)
        => (self is OldMobSkill skill && this.host.MobModifiers?.IsPreparingFromServer(skill) == true) || orig(self);

    private bool Hook_OldSkill_prepare(Hook_OldSkill.orig_prepare orig, OldSkill self, int? data)
    {
        if (self is OldMobSkill skill && skill.owner is Mob mob && this.host.IsReplicatedMob(mob)
            && this.host.MobModifiers?.IsPreparingFromServer(skill) != true)
        {
            return false;
        }
        return orig(self, data);
    }

    private void Hook_OldMobSkill_update(Hook_OldMobSkill.orig_update orig, OldMobSkill self)
    {
        if (self.owner is not Mob mob || !this.host.IsReplicatedMob(mob))
        {
            orig(self);
            return;
        }

        // Native manual skills still update their charge and execute, but never select a new attack.
        var manual = self.manual;
        var allowInAir = self.allowInAir;
        var interruptOnNoTarget = self.interruptOnNoTarget;
        self.manual = true;
        if (this.host.MobModifiers?.RestoreAttackTarget(mob, self) == true)
        {
            // Replica physics are disabled: their grounded cooldown cannot validate server-approved casts.
            self.allowInAir = true;
            self.interruptOnNoTarget = false;
        }
        try
        {
            orig(self);
        }
        finally
        {
            self.manual = manual;
            self.allowInAir = allowInAir;
            self.interruptOnNoTarget = interruptOnNoTarget;
        }
    }

    private bool Hook_Mob_moveBlocked(Hook_Mob.orig_moveBlocked orig, Mob self)
        => !this.host.IsReplicatedMob(self) && orig(self);
}
