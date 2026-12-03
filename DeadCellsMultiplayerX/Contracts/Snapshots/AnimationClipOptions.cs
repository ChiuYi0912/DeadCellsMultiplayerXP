namespace DeadCellsMultiplayerX.Contracts.Snapshots;

[Flags]
public enum AnimationClipOptions : byte
{
    None = 0,
    Reverse = 1,
    PauseOnLastFrame = 2,
    StopOnLastFrame = 4,
    HoldPose = 8,
    Paused = 16,
}
