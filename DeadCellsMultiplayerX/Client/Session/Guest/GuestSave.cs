namespace DeadCellsMultiplayerX.Client.Session.Guest;

using dc.tool;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Saves;
using ModCore.Utilities;

internal sealed class GuestSave : IDisposable
{
    private byte[]? Data { get; set; }
    private byte[]? ServerOwnerData { get; set; }

    private readonly HookGroup hookGroup;

    public GuestSave()
    {
        this.hookGroup = new();

        this.hookGroup.Subscribe(
            () => Hook__Save.save += IgnoreLocalSave,
            () => Hook__Save.save -= IgnoreLocalSave
        );

        this.hookGroup.Subscribe(
            () => Hook__File.getBytes += this.ReadServerSave,
            () => Hook__File.getBytes -= this.ReadServerSave
        );

        SessionSaves.DisableCloudSync(this.hookGroup);
    }

    public void SetSave(byte[]? data)
    {
        if (data != null && data.Length == 0)
        {
            throw new InvalidOperationException("save data Length = 0");
        }
        else
        {
            this.Data = data;
        }
    }

    internal async Task UploadOwnerSave(GuestGameSession session, CancellationToken token)
    {
        var path = System.IO.Path.GetFullPath("save/" + Save.Class.fileName(null).ToString());
        this.ServerOwnerData = await System.IO.File.ReadAllBytesAsync(path, token);
        token.ThrowIfCancellationRequested();
        await session.Server.UploadSavedata(this.ServerOwnerData);
    }

    private dc.haxe.io.Bytes ReadServerSave(Hook__File.orig_getBytes orig, dc.String file)
    {
        var data = this.Data;
        if (data == null || !string.Equals(file.ToString(),
            Save.Class.fileName(null).ToString(), StringComparison.Ordinal))
        {
            return orig(file);
        }

        var bytes = dc.haxe.io.Bytes.Class.alloc(data.Length);
        data.CopyTo(bytes.AsSpan());
        return bytes;
    }

    private static void IgnoreLocalSave(Hook__Save.orig_save _, dc.User __, bool ___) { }

    public void Dispose()
    {
        this.hookGroup.Dispose();
        this.Data = null;
    }
}
