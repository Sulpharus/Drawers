namespace Drawers.Core;

/// <summary>Free space around a unit: how far each edge may go before hitting the screen or a neighbour.</summary>
public readonly record struct Limits(int Left, int Top, int Right, int Bottom);

/// <summary>
/// Desktop geometry rules: drawers stay fully on screen and never overlap (keeping <c>gap</c> pixels apart).
/// A "unit" is a lone drawer or a whole stack of joined drawers.
/// </summary>
public static class Arrangement
{
    public static bool Overlaps(PixelRect a, PixelRect b, int gap) =>
        a.X < b.Right + gap && b.X < a.Right + gap && a.Y < b.Bottom + gap && b.Y < a.Bottom + gap;

    /// <summary>Moves <paramref name="r"/> inside <paramref name="work"/>; a unit larger than the screen keeps its top-left edge visible.</summary>
    public static PixelRect KeepInside(PixelRect r, PixelRect work) => r with
    {
        X = Math.Max(work.X, Math.Min(r.X, work.Right - r.Width)),
        Y = Math.Max(work.Y, Math.Min(r.Y, work.Bottom - r.Height)),
    };

    /// <summary>Neighbours the unit already overlaps never block it, so a bad old layout can't trap anything.</summary>
    static IEnumerable<PixelRect> Blocking(PixelRect current, IEnumerable<PixelRect> obstacles, int gap) =>
        obstacles.Where(o => !Overlaps(current, o, gap));

    /// <summary>
    /// Where a unit dragged from <paramref name="current"/> towards <paramref name="proposed"/> may go:
    /// the proposal itself, else a slide along one axis, else the furthest free point on the way. Null = stay.
    /// </summary>
    public static PixelRect? ResolveMove(PixelRect current, PixelRect proposed, IEnumerable<PixelRect> obstacles, int gap, int step)
    {
        var blocking = Blocking(current, obstacles, gap).ToList();
        bool Free(PixelRect r) => !blocking.Any(o => Overlaps(r, o, gap));
        if (Free(proposed)) return proposed;

        var alongX = proposed with { Y = current.Y };
        var alongY = proposed with { X = current.X };
        // A slide that doesn't move at all is no slide: fall through to "as close as possible".
        bool fx = alongX != current && Free(alongX), fy = alongY != current && Free(alongY);
        if (fx && fy) return Math.Abs(proposed.X - current.X) >= Math.Abs(proposed.Y - current.Y) ? alongX : alongY;
        if (fx) return alongX;
        if (fy) return alongY;

        int dx = proposed.X - current.X, dy = proposed.Y - current.Y;
        int n = Math.Max(Math.Abs(dx), Math.Abs(dy)) / Math.Max(1, step);
        for (int i = n - 1; i >= 1; i--)
        {
            var r = current with { X = current.X + dx * i / n, Y = current.Y + dy * i / n };
            if (Free(r)) return r;
        }
        return null;
    }

    /// <summary>How far each edge of <paramref name="unit"/> can grow before leaving the screen or touching a neighbour.</summary>
    public static Limits FreeSpace(PixelRect unit, PixelRect work, IEnumerable<PixelRect> obstacles, int gap)
    {
        int l = work.X, t = work.Y, r = work.Right, b = work.Bottom;
        foreach (var o in Blocking(unit, obstacles, gap))
        {
            bool sameRows = o.Y < unit.Bottom + gap && unit.Y < o.Bottom + gap;
            bool sameCols = o.X < unit.Right + gap && unit.X < o.Right + gap;
            if (sameRows && o.X >= unit.Right) r = Math.Min(r, o.X - gap);
            if (sameRows && o.Right <= unit.X) l = Math.Max(l, o.Right + gap);
            if (sameCols && o.Y >= unit.Bottom) b = Math.Min(b, o.Y - gap);
            if (sameCols && o.Bottom <= unit.Y) t = Math.Max(t, o.Bottom + gap);
        }
        return new Limits(l, t, r, b);
    }

    /// <summary>
    /// Heights for a stack of joined drawers: rolled-up members show only their title, the open one gets
    /// its full height but never more than fits above <paramref name="bottomLimit"/>.
    /// </summary>
    public static int[] StackHeights(IReadOnlyList<int> fullHeights, int open, int titleHeight, int top, int bottomLimit, int gap)
    {
        var heights = fullHeights.Select(_ => titleHeight).ToArray();
        if (open < 0 || open >= heights.Length) return heights;
        int rolledUp = top + titleHeight * heights.Length + gap * (heights.Length - 1);
        heights[open] = Math.Clamp(fullHeights[open], titleHeight, Math.Max(titleHeight, titleHeight + bottomLimit - rolledUp));
        return heights;
    }
}
