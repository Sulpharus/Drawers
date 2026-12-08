namespace Drawers.Core;

public readonly record struct Slot(double X, double Y, double Width, double Height)
{
    public double CenterX => X + Width / 2;
    public double CenterY => Y + Height / 2;
}

/// <summary>Cell metrics for one layout, in DIPs. <see cref="Icon"/> is the drawn icon size.</summary>
public readonly record struct LayoutMetrics(double CellWidth, double CellHeight, double GapX, double GapY, double Padding, double Icon = 0)
{
    /// <summary>Layout defaults, with any per-drawer <paramref name="tuning"/> values on top.</summary>
    public static LayoutMetrics For(DrawerLayout layout, IconSize size, bool labels, LayoutTuning? tuning = null)
    {
        // Tuning.Icon is the drawn size; List and Compact draw smaller than the base icon.
        double scale = layout switch { DrawerLayout.List => 0.6, DrawerLayout.Compact => 0.9, _ => 1 };
        double icon = tuning?.Icon / scale ?? IconPx(size);
        var d = layout switch
        {
            DrawerLayout.List => new LayoutMetrics(0, Math.Max(32, icon * 0.6 + 12), 0, 2, 6, Math.Round(icon * 0.6)),
            DrawerLayout.Compact => new LayoutMetrics(icon + 12, icon + 12, 4, 4, 10, icon * 0.9),
            DrawerLayout.Honeycomb => new LayoutMetrics(icon + 18, 0, 4, 4, 10, icon),
            _ => new LayoutMetrics(icon + (labels ? 36 : 16), icon + (labels ? 50 : 16), 4, 4, 10, icon), // labels need the extra room
        };
        if (tuning is null) return Hex(layout, d);
        d = d with
        {
            CellWidth = layout == DrawerLayout.List ? 0 : tuning.CellWidth ?? d.CellWidth,
            GapX = tuning.GapX ?? d.GapX,
            GapY = tuning.GapY ?? d.GapY,
            Padding = tuning.Padding ?? d.Padding,
            Icon = tuning.Icon ?? d.Icon,
        };
        d = Hex(layout, d);
        return tuning.CellHeight is { } h ? d with { CellHeight = h } : d;
    }

    // Hex cells: h = w * 2/sqrt(3)
    static LayoutMetrics Hex(DrawerLayout layout, LayoutMetrics m) =>
        layout == DrawerLayout.Honeycomb ? m with { CellHeight = m.CellWidth * 1.1547 } : m;

    public static double IconPx(IconSize size) => size switch
    {
        IconSize.Small => 32,
        IconSize.Large => 56,
        _ => 44,
    };
}

/// <summary>Pure layout math for the item area of a drawer.</summary>
public static class LayoutEngine
{
    public static (IReadOnlyList<Slot> Slots, double TotalHeight) Arrange(DrawerLayout layout, int count, double width, LayoutMetrics m,
        ItemAlignment align = ItemAlignment.Left)
    {
        var slots = new List<Slot>(count);
        if (count <= 0) return (slots, 0);
        double inner = Math.Max(1, width - 2 * m.Padding);

        switch (layout)
        {
            case DrawerLayout.List:
                for (int i = 0; i < count; i++)
                    slots.Add(new Slot(m.Padding, m.Padding + i * (m.CellHeight + m.GapY), inner, m.CellHeight));
                break;

            // Grid, Compact and Honeycomb keep fixed cells and gaps: a wider drawer fits more columns,
            // it never spreads the icons apart.
            case DrawerLayout.Honeycomb:
            {
                // Rows alternate between `cols` and `cols-1` cells; odd rows shift right by half a cell.
                double step = m.CellWidth + m.GapX;
                int cols = Math.Max(2, (int)((inner + m.GapX) / step));
                double left = m.Padding;
                double rowStep = m.CellHeight * 0.75 + m.GapY;
                int i = 0, row = 0;
                while (i < count)
                {
                    bool odd = row % 2 == 1;
                    int inRow = odd ? cols - 1 : cols;
                    for (int c = 0; c < inRow && i < count; c++, i++)
                        slots.Add(new Slot(left + c * step + (odd ? step / 2 : 0), m.Padding + row * rowStep, m.CellWidth, m.CellHeight));
                    row++;
                }
                break;
            }

            default: // Grid, Compact
            {
                int cols = Math.Max(1, (int)((inner + m.GapX) / (m.CellWidth + m.GapX)));
                for (int i = 0; i < count; i++)
                {
                    int r = i / cols, c = i % cols;
                    slots.Add(new Slot(m.Padding + c * (m.CellWidth + m.GapX), m.Padding + r * (m.CellHeight + m.GapY), m.CellWidth, m.CellHeight));
                }
                break;
            }
        }

        if (align != ItemAlignment.Left && layout != DrawerLayout.List) Align(slots, inner, align, perRow: layout != DrawerLayout.Honeycomb);

        double bottom = slots.Max(s => s.Y + s.Height);
        return (slots, bottom + m.Padding);
    }

    /// <summary>
    /// Shifts slots toward the centre or right edge of the inner area. Grid rows align one by one (like text);
    /// honeycomb moves as one block so the hex pattern stays interlocked.
    /// </summary>
    static void Align(List<Slot> slots, double inner, ItemAlignment align, bool perRow)
    {
        double f = align == ItemAlignment.Center ? 0.5 : 1;
        double left = slots.Min(s => s.X);
        var indexed = slots.Select((s, i) => (s, i)).ToList();
        IEnumerable<IEnumerable<(Slot s, int i)>> rows = perRow ? indexed.GroupBy(t => t.s.Y) : new[] { indexed };
        foreach (var row in rows)
        {
            var list = row.ToList();
            double used = list.Max(t => t.s.X + t.s.Width) - left;
            double shift = Math.Max(0, inner - used) * f;
            foreach (var (s, i) in list) slots[i] = s with { X = s.X + shift };
        }
    }

    /// <summary>Index at which a dragged item should be inserted for a drop at (x, y).</summary>
    public static int InsertIndexAt(IReadOnlyList<Slot> slots, double x, double y, DrawerLayout layout)
    {
        if (slots.Count == 0) return 0;
        if (layout == DrawerLayout.List)
        {
            for (int i = 0; i < slots.Count; i++)
                if (y < slots[i].CenterY) return i;
            return slots.Count;
        }
        int best = 0; double bestD = double.MaxValue;
        for (int i = 0; i < slots.Count; i++)
        {
            double dx = slots[i].CenterX - x, dy = slots[i].CenterY - y;
            double d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = i; }
        }
        // Dropping on the right half of a slot inserts after it.
        return x > slots[best].CenterX ? best + 1 : best;
    }
}
