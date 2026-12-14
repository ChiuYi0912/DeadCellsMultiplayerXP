namespace DeadCellsMultiplayerX.Server.World.Replication.Areas;

using dc.level;
using DeadCellsMultiplayerX.Contracts.Snapshots;

internal static class LevelCollisions
{
    internal static unsafe AreaInfo Read(LevelMap map, RectInt rect)
    {
        rect.X = Math.Max(0, rect.X);
        rect.Y = Math.Max(0, rect.Y);
        var collisions = map.collisions;
        var widthIsNonpositive = rect.Width <= 0;
        if (widthIsNonpositive || rect.Height <= 0 || rect.Width > map.wid - rect.X || rect.Height > map.hei - rect.Y
            || collisions == null || ((long)rect.Y + rect.Height - 1) * map.wid + rect.X + rect.Width > collisions.length)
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
