namespace DeadCellsMultiplayerX.Diagnostics;

using dc.hl;
using HashlinkNET.Native.Impl;
using HaxeProxy.Runtime;
using ModCore.Utilities;

internal static class ErrorDialog
{
    public static void ReportError(string message, string title = "Uncaught Exception")
    {
        var winLog = new WinLog(title.AsHaxeString(), 500, 400);
        winLog.setTextContent(message.AsHaxeString(), Ref<bool>.In(false));


        var dismissButton = new Button(winLog, "Feedback bug".AsHaxeString())
        {
            onClick = new(() => Lib_std.sys_exit.Invoke(0))
        };

        var continueButton = new Button(winLog, "Exit".AsHaxeString())
        {
            onClick = new(() => Lib_std.sys_exit.Invoke(0))
        };

        WinLogFont.HlUIsetFont(winLog.h);

        while (Lib_ui.ui_loop.Invoke(true) != 2)
        {
            dc.hxd.System.Class.timeoutTick();
        }

        winLog.destroy();
    }
}
