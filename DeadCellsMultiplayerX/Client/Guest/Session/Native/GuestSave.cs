namespace DeadCellsMultiplayerX.Client.Guest.Session.Native;

using dc.pr;
using dc.tool;
using DeadCellsMultiplayerX.Engine;
using DeadCellsMultiplayerX.Gameplay.Saves;
using ModCore.Utilities;

internal sealed class GuestSave : IDisposable
{
    private byte[]? Data { get; set; }

    private readonly HookGroup hookGroup;
    private Game? previousGame;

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

    internal void SetSave(byte[] data)
    {
        var missingSave = data is not { Length: > 0 };
        if (missingSave)
        {
            throw new InvalidDataException("The server returned an empty save.");
        }
        this.previousGame = Game.Class.ME;
        this.Data = data;
    }

    internal static Task<byte[]> ReadLocalAsync(CancellationToken token)
    {
        var path = System.IO.Path.GetFullPath("save/" + Save.Class.fileName(null).ToString());
        return System.IO.File.ReadAllBytesAsync(path, token);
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
        var game = Game.Class.ME;
        var guestStillPlaying = this.Data != null && game is { destroyed: false } && game != this.previousGame;
        this.Data = null;
        this.previousGame = null;
        if (!guestStillPlaying)
        {
            this.hookGroup.Dispose();
            return;
        }

        Hook_Game.onDispose += ReleaseAfterGame;

        void ReleaseAfterGame(Hook_Game.orig_onDispose orig, Game current)
        {
            orig(current);
            if (current == game)
            {
                Hook_Game.onDispose -= ReleaseAfterGame;
                this.hookGroup.Dispose();
            }
        }
    }
}
