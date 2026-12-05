namespace DeadCellsMultiplayerX.Contracts.Snapshots;

using DeadCellsMultiplayerX.Contracts.HeroMessages;
using MessagePack;

[MessagePackObject]
public sealed record HeroVisualEffectSample(
    [property: Key(0)] long TimeMs,
    [property: Key(1)] HeroVisualEffectData Effect);
