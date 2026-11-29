namespace DeadCellsMultiplayerX.Client.UI.DebugTools;

using HashlinkHooks = ModCore.Modules.HashlinkHooks;
using DeadCellsMultiplayerX.Diagnostics;
using dc;
using dc.h2d;
using dc.haxe.ds;
using dc.hl.types;
using dc.level;
using dc.libs.heaps;
using dc.light;
using dc.pr;
using dc.tool;
using dc.ui;
using dc.ui.debug;
using DeadCellsMultiplayerX.Client.Session;
using DeadCellsMultiplayerX.Client.UI.DebugTools.Stats;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using Hashlink.Proxy.Clousre;
using Hashlink.Proxy.Objects;
using Hashlink.Virtuals;
using HaxeProxy.Runtime;
using ModCore.Events;
using ModCore.Utilities;

public partial class DebugHUD
{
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
        group.Add(new RawHookLease(consoleHook));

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

        if (this.Debug != null && !this.Debug.destroyed)
        {
            this.Debug.destroy();
        }
    }

    private void Hook_DebugHud_initLogsUi(
        Hook_DebugHud.orig_initLogsUi orig, DebugHud self)
    {
        orig(self);
        self.logsFlow?.remove();
        self.logsFlow = null;

        this.metrics.Clear();
        this.headerCached = string.Empty;
        this.identityCached = string.Empty;
        this.expectedEntityLimit = -1;

        var flow = new Flow(self.root);
        flow.set_minHeight(50);
        flow.set_paddingLeft(10);
        flow.set_paddingRight(10);
        flow.set_paddingTop(5);
        flow.set_paddingBottom(5);
        flow.set_verticalSpacing(2);
        flow.set_horizontalAlign(new FlowAlign.Left());
        flow.set_verticalAlign(new FlowAlign.Middle());
        flow.isVertical = true;
        flow.set_backgroundTile(Tile.Class.fromColor(0, null, null, 0.4, null));
        flow.set_visible(false);

        self.logsFlow = flow;

        self.logsTexts = new EnumValueMap();

        this.headerText = new dc.h2d.Text(Assets.Class.font18, flow);
        this.headerText.set_textColor(this.TextColor);
        this.headerText.scaleX = 0.7;
        this.headerText.scaleY = 0.7;

        this.identityText = new dc.h2d.Text(Assets.Class.font18, flow);
        this.identityText.set_textColor(this.TextColor);
        this.identityText.scaleX = 0.7;
        this.identityText.scaleY = 0.7;

        this.metricsFlow = new Flow(flow)
        {
            isVertical = true
        };
        this.metricsFlow.set_verticalSpacing(1);
        this.metricsFlow.set_horizontalAlign(new FlowAlign.Left());
        this.metricsFlow.set_visible(false);

        this.BuildMetrics(this.metricsFlow);

        self.onResize();

        Logger.Information(
            "Net stats panel built: metrics={MetricCount}", this.metrics.Count);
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
        this.UpdateNetStats(self);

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
