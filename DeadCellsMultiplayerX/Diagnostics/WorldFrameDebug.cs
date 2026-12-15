namespace DeadCellsMultiplayerX.Diagnostics;

using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Frames;


#if DEBUG

/// <summary>
/// 世界帧调试开关:用于强制制造缺口,验证 NACK/重同步路径。
/// </summary>
internal static class WorldFrameDebug
{
    public static int DropServerFrames { get; set; }
    public static int SkipClientUploads { get; set; }
    public static bool ForceResync { get; set; }
    public static WorldFrameReceiver? Receiver { get; set; }

    public static bool ConsumeDropServerFrame()
    {
        var dropServerFramesIsNonpositive = DropServerFrames <= 0;
        if (dropServerFramesIsNonpositive)
        {
            return false;
        }

        DropServerFrames--;
        return true;
    }

    public static bool ConsumeSkipClientUpload()
    {
        var skipClientUploadsIsNonpositive = SkipClientUploads <= 0;
        if (skipClientUploadsIsNonpositive)
        {
            return false;
        }

        SkipClientUploads--;
        return true;
    }

    public static bool ConsumeForceResync()
    {
        if (!ForceResync)
        {
            return false;
        }

        ForceResync = false;
        return true;
    }
}
#endif
