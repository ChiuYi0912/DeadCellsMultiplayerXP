namespace DeadCellsMultiplayerX.Server;

using dc;
using dc.h3d.mat;
using dc.hxd.res;
using dc.tool;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Entities;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using DeadCellsMultiplayerX.Gameplay.Saves;
using ModCore.Utilities;

internal sealed class WorkerEnvironment(string savePath)
{
    private Sound? soundEmpty;

    internal void Configure(HookGroup group, bool hasWorkerPatches)
    {
        MobDeath.Register(group);
        PowerLifetime.Observe(group);
        SessionSaves.DisableCloudSync(group);
#if DEBUG
        ServerHitTrace.Observe(group);
        var getEnvironmentVariableMatches1 = Environment.GetEnvironmentVariable("DCMP_LOCAL_TEST_LOOT") == "1";
        if (getEnvironmentVariableMatches1)
        {
            group.Listen(new DebugLootDrop());
        }
#endif

        group.Subscribe(
            () => Hook_Loader.loadCache += this.LoadSilentAudio,
            () => Hook_Loader.loadCache -= this.LoadSilentAudio);
        group.Subscribe(
            () => Hook_Texture.dispose += this.KeepWorkerTexture,
            () => Hook_Texture.dispose -= this.KeepWorkerTexture);
        group.Subscribe(
            () => Hook__Save.fileName += this.WorkerSaveName,
            () => Hook__Save.fileName -= this.WorkerSaveName);
        if (!hasWorkerPatches)
        {
            group.Subscribe(
                () => Hook_Entity._isOnScreen += AlwaysVisible,
                () => Hook_Entity._isOnScreen -= AlwaysVisible);
            group.Subscribe(
                () => dc.hxd.Hook_Window.setFullScreen += KeepWindowed,
                () => dc.hxd.Hook_Window.setFullScreen -= KeepWindowed);
        }

        var options = Options.Class.load();
        File.Class.PATH = System.IO.Path.GetDirectoryName(savePath)!.AsHaxeString();
        Options.Class.FILE = System.IO.Path.GetFileName(System.IO.Path.GetTempFileName()).AsHaxeString();

        options.skipCinematics = true; // 跳过动画
        options.disableLoreRooms = true; // 关闭剧情房

        options.save();
    }

    private static bool AlwaysVisible(dc.Hook_Entity.orig__isOnScreen orig, dc.Entity self) => true;

    private static void KeepWindowed(dc.hxd.Hook_Window.orig_setFullScreen orig, dc.hxd.Window self, bool value) { }

    private Resource LoadSilentAudio(Hook_Loader.orig_loadCache orig, Loader self, dc.String path, dc.hl.Class c)
    {
        var cMatchesClass = c == Sound.Class;
        if (cMatchesClass)
        {
            return this.soundEmpty ??= new Sound(self.load("sfx/noSound_Error.wav".AsHaxeString()).entry);
        }

        return orig(self, path, c);
    }

    private dc.String WorkerSaveName(Hook__Save.orig_fileName orig, int? slot)
        => global::System.IO.Path.GetFileName(savePath).AsHaxeString();

    private void KeepWorkerTexture(Hook_Texture.orig_dispose orig, Texture self) { }
}
