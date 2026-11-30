namespace DeadCellsMultiplayerX.Client.World.Loot;

using dc;
using dc.en;
using dc.en.inter;
using dc.pr;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Engine.Adapters.Loot;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using NativeGoldNugget = dc.en.inter.GoldNugget;

/// <summary>Routes supported local loot generators to the authoritative world.</summary>
internal sealed class GuestLootGenerationHooks(GuestGameSession session)
{
    private readonly NativeLootCapture capture = new();

    public void RegisterHooks(HookGroup hooks)
    {
        this.capture.RegisterHooks(hooks);
        hooks.Subscribe(
            () => Hook_Level.attachRoomLoots += this.Hook_Level_attachRoomLoots,
            () => Hook_Level.attachRoomLoots -= this.Hook_Level_attachRoomLoots
        );
        hooks.Subscribe(
            () => Hook_Mob.onDie += this.Hook_Mob_onDie,
            () => Hook_Mob.onDie -= this.Hook_Mob_onDie
        );
        hooks.Subscribe(
            () => Hook_Mob.dropLoot += this.Hook_Mob_dropLoot,
            () => Hook_Mob.dropLoot -= this.Hook_Mob_dropLoot
        );
        hooks.Subscribe(
            () => Hook_GoldNugget.onDie += this.Hook_GoldNugget_onDie,
            () => Hook_GoldNugget.onDie -= this.Hook_GoldNugget_onDie
        );
        hooks.Subscribe(
            () => Hook_GoldNugget.onActivate += this.Hook_GoldNugget_onActivate,
            () => Hook_GoldNugget.onActivate -= this.Hook_GoldNugget_onActivate
        );
    }

    private void Hook_Level_attachRoomLoots(Hook_Level.orig_attachRoomLoots orig, Level self)
    {
        orig(self);


        this.capture.Run(self, () => orig(self), entity =>
        {
            if (!session.IsDisposed && entity is ItemDrop drop && NativeLoot.IsPlainRoomEquipment(self, drop))
            {
                drop.destroy();
            }
        });
    }

    private void Hook_GoldNugget_onDie(Hook_GoldNugget.orig_onDie orig, NativeGoldNugget self)
    {
        self.life = System.Math.Max(self.life, 1);
        session.ClientWorld?.RequestGoldNugget(self);
    }

    private void Hook_GoldNugget_onActivate(Hook_GoldNugget.orig_onActivate orig, NativeGoldNugget self, Hero by, bool lp)
    {
        if (ReferenceEquals(by, GuestGameSession.Game?.hero))
        {
            session.ClientWorld?.RequestGoldNugget(self);
        }
    }

    private void Hook_Mob_onDie(Hook_Mob.orig_onDie orig, Mob self)
    {
        var netId = session.ClientWorld?.GetMobNetId(self) ?? 0;
        if (netId == 0)
        {
            orig(self);
            return;
        }
        if (this.capture.Run(self._level, () => orig(self), DiscardLocalLoot))
        {
            this.RequestMobLoot(netId);
        }
    }

    private void Hook_Mob_dropLoot(Hook_Mob.orig_dropLoot orig, Mob self)
    {
        var level = self._level;
        var first = level?.newLoots?.length ?? 0;
        var netId = session.ClientWorld?.GetMobNetId(self) ?? 0;
        orig(self);
        if (level?.newLoots == null || !NativeLoot.RemoveLocalDelayedDrops(level, first))
        {
            return;
        }
        if (netId != 0)
        {
            this.RequestMobLoot(netId);
        }
    }

    private static void DiscardLocalLoot(Entity entity)
    {
        if (NativeLoot.Describe(entity) != null)
        {
            entity.destroy();
        }
    }

    private void RequestMobLoot(uint netId)
    {
        if (GuestGameSession.Game?.hero is { } hero)
        {
            _ = session.RecordHeroCommand(hero, new MobLootRequestData { SourceNetId = netId });
        }
    }
}
