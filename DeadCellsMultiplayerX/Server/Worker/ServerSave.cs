namespace DeadCellsMultiplayerX.Server.Worker;

using dc;
using dc.tool;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Saves;
using ModCore.Utilities;


internal sealed class ServerSave : IDisposable
{
    private readonly HookGroup hooks = new();
    private readonly string save = System.IO.Path.GetTempFileName();
    private readonly string settings = System.IO.Path.GetTempFileName();

    internal ServerSave()
    {
        SessionSaves.DisableCloudSync(this.hooks);
        this.hooks.Subscribe(
            () => Hook__Save.fileName += this.SaveName,
            () => Hook__Save.fileName -= this.SaveName
        );

        var options = Options.Class.load();
        File.Class.PATH = System.IO.Path.GetDirectoryName(this.save)!.AsHaxeString();
        Options.Class.FILE = System.IO.Path.GetFileName(this.settings).AsHaxeString();
        options.skipCinematics = true;
        options.disableLoreRooms = true;
        options.save();
    }

    private String SaveName(Hook__Save.orig_fileName orig, int? slot)
        => System.IO.Path.GetFileName(this.save).AsHaxeString();

    internal Task WriteAsync(byte[] data, CancellationToken token)
        => System.IO.File.WriteAllBytesAsync(this.save, data, token);

    internal Task<byte[]> ReadAsync(CancellationToken token)
        => System.IO.File.ReadAllBytesAsync(this.save, token);

    public void Dispose()
    {
        this.hooks.Dispose();
        System.IO.File.Delete(this.save);
        System.IO.File.Delete(this.settings);
    }
}
