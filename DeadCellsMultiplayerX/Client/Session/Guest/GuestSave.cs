namespace DeadCellsMultiplayerX.Client.Session.Guest;

using dc.tool;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Saves;
using ModCore.Utilities;

internal sealed class GuestSave : IDisposable
{
    private byte[]? Data { get; set; }

    private readonly HookGroup hookGroup;
    private readonly IGuestGameSessionHost Guest;

    public GuestSave(IGuestGameSessionHost guest)
    {
        this.Guest = guest;
        this.hookGroup = new();

        this.hookGroup.Subscribe(
            () => Hook__Save.save += IgnoreLocalSave,
            () => Hook__Save.save -= IgnoreLocalSave
        );

        this.hookGroup.Subscribe(
            () => Hook__File.getBytes += this.ReadServerSave,
            () => Hook__File.getBytes -= this.ReadServerSave);

        SessionSaves.DisableCloudSync(this.hookGroup);
    }

    public void SetSave(byte[]? data)
    {
        if (data != null && data.Length == 0)
        {
            this.Guest.RequestStop(true);
        }
        else
        {
            this.Data = data;
        }
    }

    internal static async Task UploadOwnerSaveAsync(GuestGameSession session, CancellationToken token)
    {
        var ownerDiffersFromLocalGuid = session.LobbyInfo.Owner != session.LocalGuid;
        if (ownerDiffersFromLocalGuid)
        {
            return;
        }

        var path = System.IO.Path.GetFullPath("save/" + Save.Class.fileName(null).ToString());
        var data = await System.IO.File.ReadAllBytesAsync(path, token);
        token.ThrowIfCancellationRequested();
        await session.Server.UploadSavedata(data);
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
