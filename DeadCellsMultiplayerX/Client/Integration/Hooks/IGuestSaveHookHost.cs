namespace DeadCellsMultiplayerX.Client.Integration.Hooks;

internal interface IGuestSaveHookHost
{
    byte[]? SaveData { get; }
}
