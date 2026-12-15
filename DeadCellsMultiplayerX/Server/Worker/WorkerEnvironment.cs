namespace DeadCellsMultiplayerX.Server.Worker;

using dc;
using dc.h3d.mat;
using dc.hxd.res;
using DeadCellsMultiplayerX.Diagnostics;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Entities;
using DeadCellsMultiplayerX.Gameplay.Mobs;
using ModCore.Utilities;

internal sealed class WorkerEnvironment : IDisposable
{
    private readonly HookGroup hooks = new();
    private Sound? soundEmpty;

    internal ServerSave Save { get; } = new();

    internal WorkerEnvironment(bool hasWorkerPatches)
    {
        MobDeath.Register(this.hooks);
        LevelPowers.Observe(this.hooks);
#if DEBUG
        ServerHitTrace.Observe(this.hooks);
        var testServer = Environment.GetEnvironmentVariable("DCMP_LOCAL_TEST_SERVER") == "1";
        if (testServer)
        {
            this.hooks.Listen(new DebugServerLifetime());
        }
        var testLoot = Environment.GetEnvironmentVariable("DCMP_LOCAL_TEST_LOOT") == "1";
        if (testLoot)
        {
            this.hooks.Listen(new DebugLootDrop());
        }
#endif

        this.hooks.Subscribe(
            () => Hook_Loader.loadCache += this.LoadSilentAudio,
            () => Hook_Loader.loadCache -= this.LoadSilentAudio);
        this.hooks.Subscribe(
            () => Hook_Texture.dispose += this.KeepWorkerTexture,
            () => Hook_Texture.dispose -= this.KeepWorkerTexture);
        if (!hasWorkerPatches)
        {
            this.hooks.Subscribe(
                () => Hook_Entity._isOnScreen += AlwaysVisible,
                () => Hook_Entity._isOnScreen -= AlwaysVisible);
            this.hooks.Subscribe(
                () => dc.hxd.Hook_Window.setFullScreen += KeepWindowed,
                () => dc.hxd.Hook_Window.setFullScreen -= KeepWindowed);
        }

    }

    public void Dispose()
    {
        this.hooks.Dispose();
        this.Save.Dispose();
    }

    private static bool AlwaysVisible(Hook_Entity.orig__isOnScreen orig, Entity self) => true;

    private static void KeepWindowed(dc.hxd.Hook_Window.orig_setFullScreen orig, dc.hxd.Window self, bool value) { }

    private Resource LoadSilentAudio(Hook_Loader.orig_loadCache orig, Loader self, String path, dc.hl.Class c)
    {
        var isSound = c == Sound.Class;
        if (isSound)
        {
            return this.soundEmpty ??= new Sound(self.load("sfx/noSound_Error.wav".AsHaxeString()).entry);
        }

        return orig(self, path, c);
    }

    private void KeepWorkerTexture(Hook_Texture.orig_dispose orig, Texture self) { }
}
