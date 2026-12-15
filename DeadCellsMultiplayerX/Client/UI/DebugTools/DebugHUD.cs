namespace DeadCellsMultiplayerX.Client.UI.DebugTools;

using dc.h2d;
using dc.hl.types;
using dc.level;
using dc.libs.heaps;
using dc.light;
using dc.pr;
using dc.tool;
using dc.ui;
using dc;
using DeadCellsMultiplayerX.Client.Guest.Session;
using DeadCellsMultiplayerX.Client.Integration.Events;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Engine;
using Hashlink.Proxy.Clousre;
using Hashlink.Proxy.Objects;
using Hashlink.Virtuals;
using HaxeProxy.Runtime;
using ModCore.Utilities;
using HashlinkHooks = ModCore.Modules.HashlinkHooks;

internal sealed class DebugHUD : IOnGuestGameInitialized, IDisposable
{
    private readonly HookGroup hookGroup = new();
    private readonly NetworkStatsPanel panel;
    private readonly GuestGameSession session;
    private DebugHud? native;

    internal DebugHUD(GuestGameSession session)
    {
        this.session = session;
        this.panel = new NetworkStatsPanel(session);
        this.RegisterHooks(this.hookGroup);
        this.hookGroup.Listen(this);
    }

    void IOnGuestGameInitialized.OnGuestGameInitialized(GuestGameSession source)
    {
        var sourceDiffersFromSessionOrSourceIsDisposed = source != this.session || source.IsDisposed;
        if (sourceDiffersFromSessionOrSourceIsDisposed)
        {
            return;
        }

        dc.ui.Console.Class.ME.flags.set("area".AsHaxeString(), 1);
        DebugFlags.Set("netstat", true);
        DebugFlags.Set("entityLabels", true);
        var nativeIsMissingOrDestroyed = this.native == null || this.native.destroyed;
        if (nativeIsMissingOrDestroyed)
        {
            this.native = new DebugHud();
        }
    }

    public void Dispose()
    {
        this.hookGroup.Dispose();
        this.DestroyNative();
    }

    private void DestroyNative()
    {
        var hud = this.native;
        this.native = null;
        if (hud is { destroyed: false })
        {
            hud.destroy();
        }
    }

    private void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_DebugHud.postUpdate += this.Hook_DebugHud_postUpdate,
            () => Hook_DebugHud.postUpdate -= this.Hook_DebugHud_postUpdate);
        group.Subscribe(
            () => Hook__DebugHud.__constructor__ += this.Hook__DebugHud___constructor__,
            () => Hook__DebugHud.__constructor__ -= this.Hook__DebugHud___constructor__);
        group.Subscribe(
            () => Hook_DebugHud.initLogsUi += this.Hook_DebugHud_initLogsUi,
            () => Hook_DebugHud.initLogsUi -= this.Hook_DebugHud_initLogsUi);
        group.Subscribe(
            () => Hook_Game.onDispose += this.Hook_Game_onDispose,
            () => Hook_Game.onDispose -= this.Hook_Game_onDispose);
        group.Subscribe(
            () => Hook__LevelDisp.__constructor__ += Hook__LevelDisp___constructor__,
            () => Hook__LevelDisp.__constructor__ -= Hook__LevelDisp___constructor__);

        var consoleHook = HashlinkHooks.Instance.CreateHook(
            "ui.$Console", "__constructor__", Hook__Console___constructor__);
        consoleHook.Enable();
        group.Add(consoleHook);

    }

    private static void Hook__Console___constructor__(HashlinkClosure orig, HashlinkObject self)
    {
        orig.DynamicInvoke(self);
        var s = self.AsHaxe<dc.ui.Console>();
        var ss = dc.ui.Console.Class;
        ss.HIDE_UI = "FDMM_HIDE_UI".AsHaxeString();
        ss.HIDE_DEBUG = "FDMM_HIDE_DEBUG".AsHaxeString();
        ss.HIDE_CONSOLE = "FDMM_HIDE_CONSOLE".AsHaxeString();
        s.activateDebug();
    }

    private static void Hook__LevelDisp___constructor__(Hook__LevelDisp.orig___constructor__ orig, LevelDisp arg1, Level p, LevelMap map, ArrayObj parallaxInfo)
    {
        orig(arg1, p, map, parallaxInfo);
        arg1.debug = new Graphics(null);
        p.scroller.addChildAt(arg1.debug, Const.Class.DP_DEBUG);
    }

    private void Hook_Game_onDispose(Hook_Game.orig_onDispose orig, Game self)
    {
        orig(self);

        this.DestroyNative();
    }

    private void Hook_DebugHud_initLogsUi(
        Hook_DebugHud.orig_initLogsUi orig, DebugHud self)
    {
        orig(self);
        this.panel.Build(self, 0xFFFFFF);
    }

    private void Hook__DebugHud___constructor__(
        Hook__DebugHud.orig___constructor__ orig, DebugHud arg1)
    {
        orig(arg1);
        arg1.root.set_visible(true);
    }

    private void Hook_DebugHud_postUpdate(
        Hook_DebugHud.orig_postUpdate orig, DebugHud self)
    {
        this.panel.UpdateNetStats(self);

        if (!self.root.visible || Game.Class.ME == null || Game.Class.ME.curLevel == null)
        {
            return;
        }

        Level currentLevel = Game.Class.ME.curLevel;

        virtual_cx_cy_gx_gy_sx_sy_ mouseData = currentLevel.getMouse();
        if (mouseData != null)
        {
            LevelMap levelMap = currentLevel.map;
            Room currentRoom = levelMap.getRoomAt(mouseData.cx, mouseData.cy);

            if (currentRoom != null)
            {
                var roomX = mouseData.cx - currentRoom.x;
                var roomY = mouseData.cy - currentRoom.y;
                self.mouse.set_text($"pixel={mouseData.sx}, {mouseData.sy} / case={mouseData.cx}, {mouseData.cy} / room={roomX}, {roomY}".AsHaxeString());
            }
        }

        var fxAlloc = currentLevel.fx.pool.nalloc;

        var activeCritters = currentLevel.countActiveCritters();
        var totalCritters = currentLevel.critters.length;

        var splattersCount = currentLevel.splatters.length;

        self.statsText.set_text($"fx={fxAlloc} critters={activeCritters}/{totalCritters} splatters={splattersCount}".AsHaxeString());

        var visibleLights = PointLight.Class.nvisible;
        var updatedLights = PointLight.Class.nupdated;
        self.lights.set_text($"lights: nvisible={visibleLights} nupdated={updatedLights}".AsHaxeString());

        var mobsLeft = currentLevel.get_mobsLeftCount();
        var totalMobs = currentLevel.get_totalMobCount();
        self.mobs.set_text($"Mobs count={mobsLeft}/{totalMobs} (exclude malaise spawned)".AsHaxeString());

        var averageFPS = self.fpsAverage.getAverage();
        self.fpsValueText.updateValue(averageFPS);

        var drawCalls = Boot.Class.ME.engine.drawCalls;
        self.drawCallsValueText.updateValue(drawCalls);

        var visibleObjects = ObjectHelper.Class.getVisibleObjectsCount(self.graphicsObjects);
        var totalObjects = self.graphicsObjects.length;
        var culledObjects = totalObjects - visibleObjects;
        self.objectVisibilityText.set_text($"Object visible: {visibleObjects} Object culled: {culledObjects}".AsHaxeString());

        var tileCount = self.getTileGroupTileCount();
        self.tileGroupCountText.set_text($"TileGroup count: {tileCount}".AsHaxeString());

        var textureCount = MemoryManagerExtender.Class.getTexturesCount(Boot.Class.ME.engine.mem);
        self.textureCountText.updateValue(textureCount);

        var textureMemoryKB = (int)(MemoryManagerExtender.Class.getTextureMemoryUsed(Boot.Class.ME.engine.mem) / 1000.0);
        self.textureMemText.updateValue(textureMemoryKB);
    }
}
