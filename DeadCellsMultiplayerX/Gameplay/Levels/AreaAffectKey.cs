namespace DeadCellsMultiplayerX.Gameplay.Levels;

using DeadCellsMultiplayerX.Contracts.Entities;

internal readonly record struct AreaAffectKey(LevelKey Level, int Cx, int Cy, int Affect);
