namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

using System.Diagnostics;
using dc.tool;
using Hashlink.Proxy.Clousre;
using ModCore.Utilities;


internal sealed class GuestSaveHookAdapter(Func<byte[]?> saveData)
{
    private readonly Func<byte[]?> saveData = saveData
            ?? throw new ArgumentNullException(nameof(saveData));

    public static void Save(Hook__Save.orig_save _, dc.User __, bool ___)
    {
    }

    public dc.haxe.io.Bytes FileGetBytes(
        Hook__File.orig_getBytes orig,
        dc.String file)
    {
        var fn = file.ToString();
        if (fn.StartsWith("user", StringComparison.Ordinal))
        {
            var data = this.saveData();
            Debug.Assert(data != null);

            var bytes = dc.haxe.io.Bytes.Class.alloc(data.Length);
            data.CopyTo(bytes.AsSpan());
            return bytes;
        }

        return orig(file);
    }

    public static bool? GetSteamCloudStatus(HashlinkClosure _) => null;

    public static void SaveSteamCloudStatus(HashlinkClosure _)
    {
    }
}
