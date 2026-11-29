namespace DeadCellsMultiplayerX.Server.Integration.Hooks;

using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using ModCore.Modules;
using ModCore;
using dc.h3d.mat;
using dc.hl.types;
using dc.hxd;
using dc.hxd.res;
using dc.libs.heaps.slib;
using dc.pr;
using dc.tool;
using DeadCellsMultiplayerX.Server.Session;
using Hashlink.Proxy.Clousre;
using HaxeProxy.Runtime;
using ModCore.Utilities;

/// <summary>
/// 进程级生命周期、资源与存档 Hook 注册与原生回调。
/// </summary>
internal sealed class ServerLifecycleHooks(IServerLifecycleHookHost host)
{
    private readonly IServerLifecycleHookHost host = host;
    private Sound? soundEmpty;

    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook_Window.setFullScreen += this.Hook_Window_setFullScreen,
            () => Hook_Window.setFullScreen -= this.Hook_Window_setFullScreen);
        group.Subscribe(
            () => Hook_Loader.loadCache += this.Hook_Loader_loadCache,
            () => Hook_Loader.loadCache -= this.Hook_Loader_loadCache);
        group.Subscribe(
            () => Hook_Texture.dispose += this.Hook_Texture_dispose,
            () => Hook_Texture.dispose -= this.Hook_Texture_dispose);
        group.Subscribe(
            () => dc.libs.heaps.slib.assets.Hook__Atlas.load += this.Hook__Atlas_load,
            () => dc.libs.heaps.slib.assets.Hook__Atlas.load -= this.Hook__Atlas_load);
        group.Subscribe(
            () => Hook__Save.fileName += this.Hook__Save_fileName,
            () => Hook__Save.fileName -= this.Hook__Save_fileName);
        group.Subscribe(
            () => Hook_TitleScreen.initTitleScreen += this.Hook_TitleScreen_initTitleScreen,
            () => Hook_TitleScreen.initTitleScreen -= this.Hook_TitleScreen_initTitleScreen);

        if (GameInfo.Platform == GameInfo.PlatformKind.Steam)
        {
            group.Add(new RawHookLease(HashlinkHooks.Instance.CreateHook(
                "tool.$File", "getSteamCloudStatus", this.Hook__File_getSteamCloudStatus)));
            group.Add(new RawHookLease(HashlinkHooks.Instance.CreateHook(
                "tool.$File", "saveSteamCloudStatus", this.Hook__File_saveSteamCloudStatus)));
        }
    }
    /// <summary>
    /// 服务端窗口不需要全屏切换。
    /// </summary>
    private void Hook_Window_setFullScreen(Hook_Window.orig_setFullScreen orig, Window self, bool v)
    {
    }

    /// <summary>
    /// 减少不必要的资源加载。
    /// </summary>
    private Resource Hook_Loader_loadCache(
        Hook_Loader.orig_loadCache orig,
        Loader self,
        dc.String path,
        dc.hl.Class c)
    {
        if (c == Sound.Class)
        {
            return this.soundEmpty ??= new Sound(
                self.load("sfx/noSound_Error.wav".AsHaxeString()).entry);
        }

        return orig(self, path, c);
    }

    /// <summary>
    /// 服务端不需要释放纹理。
    /// </summary>
    private void Hook_Texture_dispose(Hook_Texture.orig_dispose orig, Texture self)
    {
    }

    /// <summary>
    /// 记录图集路径，供快照使用。
    /// </summary>
    private SpriteLib Hook__Atlas_load(
        dc.libs.heaps.slib.assets.Hook__Atlas.orig_load orig,
        dc.String atlasPath,
        HlAction onReload,
        ArrayObj notZeroBaseds,
        ArrayObj properties)
    {
        var lib = orig(atlasPath, onReload, notZeroBaseds, properties);
        this.host.RecordAtlas(lib, atlasPath.ToString());
        return lib;
    }

    /// <summary>
    /// 使用临时存档文件名，避免影响本地存档。
    /// </summary>
    private dc.String Hook__Save_fileName(Hook__Save.orig_fileName orig, int? slot) => global::System.IO.Path.GetFileName(this.host.SavePath).AsHaxeString();

    /// <summary>
    /// 首个 TitleScreen 初始化时创建服务端会话。
    /// </summary>
    private void Hook_TitleScreen_initTitleScreen(
        Hook_TitleScreen.orig_initTitleScreen orig,
        TitleScreen self,
        SpriteLib titleLib,
        Ref<int> bgType)
    {
        orig(self, titleLib, bgType);

        if (this.host.IsStopping || this.host.HasSession)
        {
            return;
        }

        var session = new ServerSession();
        this.host.AttachSession(session);
    }

    private bool? Hook__File_getSteamCloudStatus(HashlinkClosure orig) => null;

    private void Hook__File_saveSteamCloudStatus(HashlinkClosure orig)
    {
    }
}
