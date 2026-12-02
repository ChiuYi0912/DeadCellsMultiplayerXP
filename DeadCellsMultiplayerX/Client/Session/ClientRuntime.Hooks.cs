namespace DeadCellsMultiplayerX.Client.Session;

using dc.en;
using dc.pr;
using dc.shader;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Client.Integration.Events;
using DeadCellsMultiplayerX.Engine.Adapters.Mobs.Death;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using Hashlink.Virtuals;
using ModCore.Events;

internal sealed partial class ClientRuntime
{
    private void RegisterHooks(HookGroup group)
    {
        MobDeathHooks.Register(group);
        group.Subscribe(
            () => Hook_Hero.postUpdate += Hook_Hero_postUpdate,
            () => Hook_Hero.postUpdate -= Hook_Hero_postUpdate);
        group.Subscribe(
            () => Hook_TitleScreen.onDispose += Hook_TitleScreen_onDispose,
            () => Hook_TitleScreen.onDispose -= Hook_TitleScreen_onDispose);
        group.Subscribe(
            () => Hook_GlowKey.applyGlowData += Hook_GlowKey_applyGlowData,
            () => Hook_GlowKey.applyGlowData -= Hook_GlowKey_applyGlowData);
        group.Subscribe(
            () => Hook_TitleScreen.mainMenu += this.Hook_TitleScreen_mainMenu,
            () => Hook_TitleScreen.mainMenu -= this.Hook_TitleScreen_mainMenu);
        group.Subscribe(
            () => Hook__TitleScreen.__constructor__ += Hook__TitleScreen___constructor__,
            () => Hook__TitleScreen.__constructor__ -= Hook__TitleScreen___constructor__);

    }

    private static void Hook_Hero_postUpdate(Hook_Hero.orig_postUpdate orig, Hero self)
    {
        orig(self);
        EventSystem.BroadcastEvent<IOnLocalHeroPostUpdate, Hero>(self);
    }

    private static void Hook_TitleScreen_onDispose(Hook_TitleScreen.orig_onDispose orig, TitleScreen self)
    {
        orig(self);
        EventSystem.BroadcastEvent<IOnLobbyMenuDisposed>();
    }

    private static void Hook_GlowKey_applyGlowData(Hook_GlowKey.orig_applyGlowData orig, GlowKey self,
        int i, virtual_animationIntensity_animationScale_animationSpeed_animationTextureMask_inner_key_outer_power_ glowData)
    {
        if (self.colorsCount__ <= i)
        {
            self.colorsCount__ = i + 1;
            self.constModified = true;
        }

        orig(self, i, glowData);
    }

    private static void Hook__TitleScreen___constructor__(Hook__TitleScreen.orig___constructor__ orig, TitleScreen arg1, bool? playMusic) => orig(arg1, playMusic);

    private void Hook_TitleScreen_mainMenu(
        Hook_TitleScreen.orig_mainMenu orig, TitleScreen self)
    {
        orig(self);

        const int index = 1;

        var color = (255 << 16) | (215 << 8) | 0;
        BuildMenuChild("Online", this.OpenLobby, color: color);

        var wrapper = self.menuItemsWrapper;
        var menu = wrapper.children.getDyn(wrapper.children.length - 1);
        wrapper.removeChild(menu);
        wrapper.addChildAt(menu, index);

        var item = self.menuItems.pop();
        self.menuItems.insert(index, item);

        self.fControlLabel.reflow();
        self.select(0, default);

#if DEBUG
        DebugLauncher.TriggerAutoJoin();
#endif
    }
}
