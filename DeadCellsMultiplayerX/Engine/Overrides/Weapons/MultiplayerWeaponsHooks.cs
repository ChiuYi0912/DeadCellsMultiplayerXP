namespace DeadCellsMultiplayerX.Engine.Overrides.Weapons;

using dc;
using dc.tool.hero;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using HaxeProxy.Runtime;
using Manager = dc.tool.hero.Hook_HeroWeaponsManager;


internal static class MultiplayerWeaponsHooks
{
    public static void Register(HookGroup hooks)
    {
        hooks.Subscribe(
            () => Manager.addWeaponLock += Hook_HeroWeaponsManager_addWeaponLock,
            () => Manager.addWeaponLock -= Hook_HeroWeaponsManager_addWeaponLock
        );

        hooks.Subscribe(
            () => Manager.applyHudLockFade += Hook_HeroWeaponsManager_applyHudLockFade,
            () => Manager.applyHudLockFade -= Hook_HeroWeaponsManager_applyHudLockFade
        );

        hooks.Subscribe(
           () => Manager.removeWeaponLock += Hook_HeroWeaponsManager_removeWeaponLock,
           () => Manager.removeWeaponLock -= Hook_HeroWeaponsManager_removeWeaponLock
       );
    }

    private static void Hook_HeroWeaponsManager_removeWeaponLock(Manager.orig_removeWeaponLock orig, HeroWeaponsManager self, String str, Ref<int> id)
    {
        if (self is MultiplayerWeaponsManager manager)
        {
            manager.RemoveWeaponLock(str.ToString(), id);
            return;
        }
        orig(self, str, id);
    }

    private static void Hook_HeroWeaponsManager_applyHudLockFade(Manager.orig_applyHudLockFade orig, HeroWeaponsManager self)
    {
        if (self is MultiplayerWeaponsManager manager)
        {
            manager.RefreshWeaponLockHud();
            return;
        }
        orig(self);
    }

    private static void Hook_HeroWeaponsManager_addWeaponLock(Manager.orig_addWeaponLock orig, HeroWeaponsManager self, String str, Ref<int> id)
    {
        if (self is MultiplayerWeaponsManager manager)
        {
            manager.AddWeaponLock(str.ToString(), id);
            return;
        }
        orig(self, str, id);
    }

}
