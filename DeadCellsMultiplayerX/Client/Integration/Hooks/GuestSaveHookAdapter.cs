namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

using DeadCellsMultiplayerX.Engine.Hooks.Shared;
using Hashlink.Proxy.Clousre;
using ModCore.Utilities;
using ModCore;
using System.Diagnostics;
using dc.tool;

internal sealed class GuestSaveHookAdapter(IGuestSaveHookHost host)
{
    private readonly IGuestSaveHookHost host = host;

    internal void RegisterHooks(HookGroup group)
    {
        group.Subscribe(
            () => Hook__Save.save += Hook__Save_save,
            () => Hook__Save.save -= Hook__Save_save);

        group.Subscribe(
            () => Hook__File.getBytes += this.Hook__File_getBytes,
            () => Hook__File.getBytes -= this.Hook__File_getBytes);

        if (GameInfo.Platform == GameInfo.PlatformKind.Steam)
        {
            group.Add(new RawHookLease(
                ModCore.Modules.HashlinkHooks.Instance.CreateHook(
                    "tool.$File",
                    "getSteamCloudStatus",
                    GuestSaveHookAdapter.Hook__File_getSteamCloudStatus)));

            group.Add(new RawHookLease(
                ModCore.Modules.HashlinkHooks.Instance.CreateHook(
                    "tool.$File",
                    "saveSteamCloudStatus",
                    GuestSaveHookAdapter.Hook__File_saveSteamCloudStatus)));
        }
    }
    private static void Hook__Save_save(Hook__Save.orig_save _, dc.User __, bool ___)
    {
    }

    private dc.haxe.io.Bytes Hook__File_getBytes(
        Hook__File.orig_getBytes orig,
        dc.String file)
    {
        var fn = file.ToString();
        if (fn.StartsWith("user", StringComparison.Ordinal))
        {
            var data = this.host.SaveData;
            Debug.Assert(data != null);

            var bytes = dc.haxe.io.Bytes.Class.alloc(data.Length);
            data.CopyTo(bytes.AsSpan());
            return bytes;
        }

        return orig(file);
    }

    private static bool? Hook__File_getSteamCloudStatus(HashlinkClosure _) => null;

    private static void Hook__File_saveSteamCloudStatus(HashlinkClosure _)
    {
    }
}
