namespace DeadCellsMultiplayerX.Server.Session.World.Areas;

using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Contracts.Snapshots;

internal static class LevelCollisions
{
    internal static unsafe AreaInfo Read(int subLevelId, RectInt rect)
    {
        var map = GameLevels.At(dc.pr.Game.Class.ME, subLevelId)?.map
            ?? throw new InvalidDataException("Requested sub-level is not loaded.");
        rect.X = Math.Max(0, rect.X);
        rect.Y = Math.Max(0, rect.Y);
        var collisions = map.collisions ?? throw new InvalidDataException("Level has no collision map.");
        var outsideMap = rect.Width <= 0 || rect.Height <= 0 || rect.Width > map.wid - rect.X || rect.Height > map.hei - rect.Y
            || (((long)rect.Y + rect.Height - 1) * map.wid) + rect.X + rect.Width > collisions.length;
        if (outsideMap)
        {
            throw new InvalidDataException("Requested area is outside the collision map.");
        }

        var cells = new int[checked(rect.Width * rect.Height)];
        var source = new ReadOnlySpan<int>((void*)collisions.bytes, collisions.length);
        for (var y = 0; y < rect.Height; y++)
        {
            source.Slice(((rect.Y + y) * map.wid) + rect.X, rect.Width).CopyTo(cells.AsSpan(y * rect.Width));
        }
        return new AreaInfo { Rect = rect, Collision = cells };
    }
}
