using System.Windows;
using Drawers.Core;
using Drawers.Interop;
using Drawers.Services;
using Drawers.Views;

namespace Drawers;

/// <summary>A window living on the desktop layer that the manager positions in physical pixels.</summary>
public interface IDesktopWidget
{
    IntPtr Handle { get; }
    void PlaceAt(int x, int y, int width, int height);
}

/// <summary>
/// Placement rules: every drawer (or stack of joined drawers) stays fully on one screen and never
/// overlaps another; joined drawers share a width and only one of them is open at a time.
/// </summary>
public sealed partial class DrawerManager
{
    readonly Dictionary<Guid, GroupTitleWindow> _titles = new();
    bool _laying;

    // ── Units and geometry ────────────────────────────────────────────

    public DrawerGroup? GroupOf(Drawer d) => Config.Groups.FirstOrDefault(g => g.Members.Contains(d.Id));

    DrawerWindow? WindowOf(Guid drawerId) => _windows.FirstOrDefault(w => w.Vm.Model.Id == drawerId);

    /// <summary>A unit is a whole group or a single drawer window.</summary>
    public object UnitOf(DrawerWindow w) => GroupOf(w.Vm.Model) is { } g ? g : w;

    IEnumerable<DrawerWindow> WindowsOf(object unit) => unit is DrawerGroup g
        ? g.Members.Select(WindowOf).OfType<DrawerWindow>()
        : new[] { (DrawerWindow)unit };

    IEnumerable<Window> AllWindowsOf(object unit)
    {
        foreach (var w in WindowsOf(unit)) yield return w;
        if (unit is DrawerGroup g && _titles.TryGetValue(g.Id, out var t)) yield return t;
    }

    static PixelRect P(RECT r) => new(r.Left, r.Top, r.Width, r.Height);
    static RECT R(PixelRect p) => new() { Left = p.X, Top = p.Y, Right = p.Right, Bottom = p.Bottom };

    static PixelRect? ScreenRect(Window w) =>
        w is IDesktopWidget d && d.Handle != IntPtr.Zero && w.IsVisible && Native.GetWindowRect(d.Handle, out var r) ? P(r) : null;

    static PixelRect Union(IEnumerable<PixelRect> rects)
    {
        var list = rects.ToList();
        if (list.Count == 0) return default;
        int l = list.Min(r => r.X), t = list.Min(r => r.Y), rt = list.Max(r => r.Right), b = list.Max(r => r.Bottom);
        return new PixelRect(l, t, rt - l, b - t);
    }

    PixelRect UnitRect(object unit) => Union(AllWindowsOf(unit).Select(ScreenRect).OfType<PixelRect>());

    /// <summary>
    /// Everything a unit must keep clear of: all other drawers and stack titles on screen, each grown by the gap to
    /// keep from it (so callers pass gap 0). Transparent drawers have no visible edge, so they may touch their
    /// neighbours: that's what lets icons-only drawers line up into one even grid.
    /// </summary>
    List<PixelRect> Obstacles(object unit)
    {
        var mine = AllWindowsOf(unit).ToHashSet();
        bool clearUnit = WindowsOf(unit).All(w => w.Vm.Transparent);
        var list = new List<PixelRect>();
        foreach (var w in _windows.Cast<Window>().Concat(_titles.Values))
        {
            if (mine.Contains(w) || ScreenRect(w) is not { } r) continue;
            int g = clearUnit || w is DrawerWindow { Vm.Transparent: true } ? 0 : Gap(r);
            list.Add(new PixelRect(r.X - g, r.Y - g, r.Width + 2 * g, r.Height + 2 * g));
        }
        return list;
    }

    static PixelRect WorkFor(PixelRect r) => P(Native.WorkAreaFor(R(r)));
    static double ScaleAt(PixelRect r) => Native.ScaleFor(R(r));
    int Gap(PixelRect at) => (int)Math.Round(8 * ScaleAt(at));
    int StackGap(PixelRect at) => (int)Math.Round(4 * ScaleAt(at));
    int TitlePx(PixelRect at) => (int)Math.Round(DrawerWindow.TitleHeight * ScaleAt(at));
    int GroupTitlePx(PixelRect at) => (int)Math.Round(30 * ScaleAt(at));
    int Grid(PixelRect at) => Math.Max(1, (int)Math.Round(Config.Settings.GridSize * ScaleAt(at)));

    // ── Layout ────────────────────────────────────────────────────────

    public void LayoutAll()
    {
        foreach (var g in Config.Groups.ToList()) Relayout(g);
        foreach (var w in _windows.Where(w => GroupOf(w.Vm.Model) is null).ToList()) Relayout(w);
    }

    public void Relayout(DrawerWindow w) => Relayout(UnitOf(w));

    /// <summary>Places a unit from its model: kept on screen, open drawer limited to the free space below.</summary>
    public void Relayout(object unit)
    {
        if (_laying) return;
        _laying = true;
        try
        {
            if (unit is DrawerGroup g) LayoutGroup(g);
            else LayoutSingle((DrawerWindow)unit);
        }
        finally { _laying = false; }
    }

    void LayoutSingle(DrawerWindow w)
    {
        var b = w.Vm.Model.Bounds;
        int title = TitlePx(b);
        var work = WorkFor(b);
        int width = Math.Min(b.Width, work.Width);
        // Keep it on screen at its rolled-up size, then open it only as far as there is room.
        var head = Arrangement.KeepInside(new PixelRect(b.X, b.Y, width, title), work);
        int height = title;
        if (!w.Vm.Collapsed)
        {
            var free = Arrangement.FreeSpace(head, work, Obstacles(w), 0);
            // A transparent drawer is exactly as tall as its icons need (its saved height is kept for glass mode).
            int want = w.Vm.Transparent ? w.FitHeightPx(width, ScaleAt(head)) : b.Height;
            height = Math.Clamp(want, title, Math.Max(title, free.Bottom - head.Y));
        }
        if (head.X != b.X || head.Y != b.Y || width != b.Width) { w.Vm.Model.Bounds = b with { X = head.X, Y = head.Y, Width = width }; w.Vm.Touch(); }
        w.PlaceAt(head.X, head.Y, width, height);
    }

    void LayoutGroup(DrawerGroup g)
    {
        var members = g.Members.Select(id => Config.Drawers.FirstOrDefault(d => d.Id == id)).OfType<Drawer>().ToList();
        if (members.Count == 0) return;
        var first = members[0].Bounds;
        int title = TitlePx(first), gap = StackGap(first);
        int heading = string.IsNullOrWhiteSpace(g.Title) ? 0 : GroupTitlePx(first);
        var work = WorkFor(first);
        int width = Math.Min(first.Width, work.Width);

        // Fit the rolled-up stack (plus its title) on screen, then give the open drawer the room below.
        int rolledUp = heading + title * members.Count + gap * (members.Count - 1);
        var all = Arrangement.KeepInside(new PixelRect(first.X, first.Y - heading, width, rolledUp), work);
        int top = all.Y + heading;
        var unit = (object)g;
        var free = Arrangement.FreeSpace(all, work, Obstacles(unit), 0);
        int open = g.Open is { } o ? g.Members.IndexOf(o) : -1;
        var heights = Arrangement.StackHeights(members.Select(m => m.Bounds.Height).ToList(), open, title, top, free.Bottom, gap);

        int y = top;
        for (int i = 0; i < members.Count; i++)
        {
            var m = members[i];
            m.Bounds = m.Bounds with { X = all.X, Y = y, Width = width };
            if (WindowOf(m.Id) is { } w)
            {
                w.Vm.Collapsed = i != open;
                w.PlaceAt(all.X, y, width, heights[i]);
            }
            y += heights[i] + gap;
        }
        UpdateGroupTitle(g, new PixelRect(all.X, all.Y, width, heading));
        _app.Config.Changed();
    }

    void UpdateGroupTitle(DrawerGroup g, PixelRect rect)
    {
        bool wanted = !string.IsNullOrWhiteSpace(g.Title) && rect.Height > 0;
        _titles.TryGetValue(g.Id, out var t);
        if (!wanted)
        {
            if (t is not null) { _titles.Remove(g.Id); t.Close(); }
            return;
        }
        if (t is null)
        {
            t = new GroupTitleWindow(g, this);
            _titles[g.Id] = t;
            t.Show();
            if (Hidden) t.Visibility = Visibility.Hidden;
        }
        t.SetTitle(g.Title!);
        t.PlaceAt(rect.X, rect.Y, rect.Width, rect.Height);
    }

    // ── Dragging (drawers and stack titles) ───────────────────────────

    object? _dragUnit;
    PixelRect _dragStart;
    bool _dragMoved;

    public bool CanMove(object unit) =>
        !Config.Settings.LockLayout && WindowsOf(unit).All(w => !w.Vm.Locked);

    public bool BeginDrag(object unit)
    {
        if (!CanMove(unit)) return false;
        _dragUnit = unit;
        _dragStart = UnitRect(unit);
        _dragMoved = false;
        return true;
    }

    /// <summary>Follows the cursor (total offset since the drag began), snapped to the grid and kept legal.</summary>
    public void DragBy(int dx, int dy)
    {
        if (_dragUnit is null) return;
        var proposed = _dragStart with { X = _dragStart.X + dx, Y = _dragStart.Y + dy };
        var work = WorkFor(proposed);
        int grid = Grid(proposed);
        proposed = proposed with { X = Snapping.Snap(proposed.X, grid, work.X), Y = Snapping.Snap(proposed.Y, grid, work.Y) };
        proposed = Arrangement.KeepInside(proposed, work);
        var current = UnitRect(_dragUnit);
        if (Arrangement.ResolveMove(current, proposed, Obstacles(_dragUnit), 0, grid) is not { } target) return;
        int mx = target.X - current.X, my = target.Y - current.Y;
        if (mx == 0 && my == 0) return;
        foreach (var w in AllWindowsOf(_dragUnit))
            if (ScreenRect(w) is { } r) ((IDesktopWidget)w).PlaceAt(r.X + mx, r.Y + my, r.Width, r.Height);
        _dragMoved = true;
    }

    /// <summary>Ends a drag; returns whether anything moved (false = it was a click).</summary>
    public bool EndDrag()
    {
        var unit = _dragUnit;
        _dragUnit = null;
        if (unit is null || !_dragMoved) return false;
        foreach (var w in WindowsOf(unit))
            if (ScreenRect(w) is { } r) w.Vm.Model.Bounds = w.Vm.Model.Bounds with { X = r.X, Y = r.Y };
        Relayout(unit); // the new spot may have more (or less) room below
        _app.Config.Changed();
        return true;
    }

    // ── Resizing ──────────────────────────────────────────────────────

    /// <summary>Limits a live resize so the unit stays on screen and clear of its neighbours.</summary>
    public RECT ConstrainSizing(DrawerWindow w, RECT r)
    {
        var unit = UnitOf(w);
        if (ScreenRect(w) is not { } cur) return r;
        var unitRect = UnitRect(unit);
        var work = WorkFor(unitRect);
        const int gap = 0; // the obstacles carry their gaps
        var free = Arrangement.FreeSpace(unitRect, work, Obstacles(unit), gap);
        int minW = (int)(168 * ScaleAt(cur)), minH = (int)(96 * ScaleAt(cur));

        r.Left = Math.Max(r.Left, free.Left);
        r.Right = Math.Min(r.Right, free.Right);
        if (unit is DrawerGroup g)
        {
            r.Top = cur.Y; // a stack grows downwards only
            // Everything below this drawer moves with its bottom edge, so it may only grow until the
            // lowest drawer reaches the screen edge or a neighbour.
            var below = g.Members.SkipWhile(id => id != w.Vm.Model.Id).Skip(1).Select(WindowOf).OfType<DrawerWindow>()
                .Select(ScreenRect).OfType<PixelRect>().ToList();
            int belowHeight = below.Sum(b => b.Height + StackGap(cur));
            r.Bottom = Math.Min(r.Bottom, free.Bottom - belowHeight);
        }
        else
        {
            r.Top = Math.Max(r.Top, free.Top);
            r.Bottom = Math.Min(r.Bottom, free.Bottom);
        }
        bool fitted = unit is DrawerWindow { Vm.Transparent: true, Vm.Collapsed: false };
        if (fitted)
        {
            // Only the width is the user's: the height follows the icons for the new width.
            r.Top = cur.Y;
            r.Bottom = r.Top + Math.Min(w.FitHeightPx(r.Width, ScaleAt(cur)), free.Bottom - r.Top);
        }
        if (r.Width < minW || (!fitted && r.Height < minH)) r = R(cur);
        else if (Obstacles(unit).Any(o => !Arrangement.Overlaps(unitRect, o, gap) && Arrangement.Overlaps(P(r), o, gap))) r = R(cur);

        if (unit is DrawerGroup grp) FollowStack(grp, w, P(r));
        return r;
    }

    /// <summary>During a stack resize: the other members take the new width and slide with the bottom edge.</summary>
    void FollowStack(DrawerGroup g, DrawerWindow resizing, PixelRect r)
    {
        int gap = StackGap(r);
        int y = 0;
        bool after = false;
        foreach (var id in g.Members)
        {
            if (WindowOf(id) is not { } w || ScreenRect(w) is not { } wr) continue;
            if (w == resizing) { after = true; y = r.Bottom + gap; continue; }
            if (after) { w.PlaceAt(r.X, y, r.Width, wr.Height); y += wr.Height + gap; }
            else w.PlaceAt(r.X, wr.Y, r.Width, wr.Height);
        }
        if (_titles.TryGetValue(g.Id, out var t) && ScreenRect(t) is { } tr) t.PlaceAt(r.X, tr.Y, r.Width, tr.Height);
    }

    public void EndSizing(DrawerWindow w)
    {
        if (ScreenRect(w) is not { } r) return;
        var unit = UnitOf(w);
        if (unit is DrawerGroup g)
        {
            foreach (var m in WindowsOf(g))
                m.Vm.Model.Bounds = m.Vm.Model.Bounds with { X = r.X, Width = r.Width };
            if (!w.Vm.Collapsed) w.Vm.Model.Bounds = w.Vm.Model.Bounds with { Height = r.Height };
        }
        else
        {
            bool keepHeight = w.Vm.Collapsed || w.Vm.Transparent; // a transparent drawer's height is fitted, not chosen
            w.Vm.Model.Bounds = new PixelRect(r.X, r.Y, r.Width, keepHeight ? w.Vm.Model.Bounds.Height : r.Height);
        }
        Relayout(unit);
        _app.Config.Changed();
    }

    // ── Rolling up and joining ────────────────────────────────────────

    /// <summary>Chevron / double-click / menu: in a stack this opens the drawer (rolling up the rest) or rolls it up.</summary>
    public void ToggleRolledUp(DrawerWindow w)
    {
        if (GroupOf(w.Vm.Model) is { } g)
        {
            g.Open = g.Open == w.Vm.Model.Id ? null : w.Vm.Model.Id;
            Relayout(g);
        }
        else
        {
            w.Vm.Collapsed = !w.Vm.Collapsed; // → Relayout via the view model
        }
    }

    /// <summary>A click on a stacked drawer's title opens it and rolls up the others.</summary>
    public void TitleClicked(DrawerWindow w)
    {
        if (GroupOf(w.Vm.Model) is not { } g || g.Open == w.Vm.Model.Id) return;
        g.Open = w.Vm.Model.Id;
        Relayout(g);
    }

    /// <summary>What "Join with" offers: other drawers, one entry per stack.</summary>
    public IEnumerable<(string Label, DrawerWindow Target)> JoinTargets(DrawerWindow w)
    {
        var mine = GroupOf(w.Vm.Model);
        var seen = new HashSet<DrawerGroup>();
        foreach (var other in _windows.Where(o => o != w))
        {
            var g = GroupOf(other.Vm.Model);
            if (g is not null && (g == mine || !seen.Add(g))) continue;
            var label = g is null ? other.Vm.Title
                : $"Stack: {(string.IsNullOrWhiteSpace(g.Title) ? string.Join(", ", WindowsOf(g).Select(x => x.Vm.Title)) : g.Title)}";
            yield return (label, other);
        }
    }

    /// <summary>Adds a drawer to the bottom of target's stack (making one if needed).</summary>
    public void Join(DrawerWindow w, DrawerWindow target)
    {
        var before = Snapshot();
        RemoveFromGroup(w.Vm.Model.Id, relayout: true);
        var g = GroupOf(target.Vm.Model);
        if (g is null)
        {
            g = new DrawerGroup { Members = { target.Vm.Model.Id } };
            Config.Groups.Add(g);
        }
        g.Members.Add(w.Vm.Model.Id);
        g.Open = w.Vm.Model.Id;
        Relayout(g);
        if (!Fits(g))
        {
            Restore(before);
            Dialogs.Info("Not enough room", $"There isn't enough free space under “{target.Vm.Title}” to add “{w.Vm.Title}”. Move the stack somewhere with more room, then try again.");
        }
        else
        {
            // Stacked drawers are always glass: a stack needs its titles and edges to be usable.
            foreach (var m in WindowsOf(g).Where(m => m.Vm.Transparent)) m.Vm.Transparent = false;
        }
        _app.Config.Changed();
    }

    public void Leave(DrawerWindow w)
    {
        if (GroupOf(w.Vm.Model) is null) return;
        RemoveFromGroup(w.Vm.Model.Id, relayout: true);
        w.Vm.Model.Bounds = FreeSpot(w.Vm.Model.Bounds) with { Height = w.Vm.Model.Bounds.Height };
        w.Vm.Collapsed = false;
        Relayout(w);
        _app.Config.Changed();
    }

    public void MoveInGroup(DrawerWindow w, int delta)
    {
        if (GroupOf(w.Vm.Model) is not { } g) return;
        int i = g.Members.IndexOf(w.Vm.Model.Id), j = i + delta;
        if (j < 0 || j >= g.Members.Count) return;
        // The stack stays where it is: its top position belongs to whoever is on top.
        var top = Config.Drawers.First(d => d.Id == g.Members[0]).Bounds;
        (g.Members[i], g.Members[j]) = (g.Members[j], g.Members[i]);
        var newTop = Config.Drawers.First(d => d.Id == g.Members[0]);
        newTop.Bounds = newTop.Bounds with { X = top.X, Y = top.Y };
        Relayout(g);
        _app.Config.Changed();
    }

    public void SetGroupTitle(DrawerGroup g)
    {
        if (Dialogs.Prompt("Stack title", "Title (leave empty for none)", g.Title ?? "") is not { } title) return;
        var before = Snapshot();
        g.Title = title.Length == 0 ? null : title;
        Relayout(g);
        if (!Fits(g))
        {
            Restore(before);
            Dialogs.Info("Not enough room", "There isn't enough free space above this stack for a title. Move it down a little, then try again.");
        }
        _app.Config.Changed();
    }

    public void Ungroup(DrawerGroup g)
    {
        foreach (var id in g.Members.ToList().Skip(1).Reverse())
            if (WindowOf(id) is { } w) Leave(w);
        RemoveGroupIfSmall(g);
    }

    /// <summary>Drops a drawer from its stack; a stack of one is dissolved.</summary>
    void RemoveFromGroup(Guid drawerId, bool relayout)
    {
        if (Config.Groups.FirstOrDefault(x => x.Members.Contains(drawerId)) is not { } g) return;
        int index = g.Members.IndexOf(drawerId);
        var top = Config.Drawers.FirstOrDefault(d => d.Id == g.Members[0])?.Bounds;
        g.Members.Remove(drawerId);
        if (g.Open == drawerId) g.Open = g.Members.FirstOrDefault();
        if (index == 0 && top is { } t && g.Members.Count > 0 && Config.Drawers.FirstOrDefault(d => d.Id == g.Members[0]) is { } nt)
            nt.Bounds = nt.Bounds with { X = t.X, Y = t.Y };
        if (!RemoveGroupIfSmall(g) && relayout) Relayout(g);
    }

    bool RemoveGroupIfSmall(DrawerGroup g)
    {
        if (g.Members.Count >= 2) return false;
        Config.Groups.Remove(g);
        if (_titles.Remove(g.Id, out var t)) t.Close();
        foreach (var id in g.Members)
            if (WindowOf(id) is { } w) { w.Vm.Collapsed = false; Relayout(w); }
        return true;
    }

    bool Fits(DrawerGroup g)
    {
        if (!Config.Groups.Contains(g)) return true;
        var rect = UnitRect(g);
        var work = WorkFor(rect);
        if (rect.X < work.X || rect.Y < work.Y || rect.Right > work.Right || rect.Bottom > work.Bottom) return false;
        return !Obstacles(g).Any(o => Arrangement.Overlaps(rect, o, 0));
    }

    // Undo support for join/title attempts that don't fit.
    sealed record LayoutSnapshot(List<DrawerGroup> Groups, Dictionary<Guid, (PixelRect Bounds, bool Collapsed)> Drawers);

    LayoutSnapshot Snapshot() => new(
        Config.Groups.Select(g => new DrawerGroup { Id = g.Id, Title = g.Title, Members = g.Members.ToList(), Open = g.Open }).ToList(),
        Config.Drawers.ToDictionary(d => d.Id, d => (d.Bounds, d.Collapsed)));

    void Restore(LayoutSnapshot s)
    {
        Config.Groups.Clear();
        Config.Groups.AddRange(s.Groups);
        foreach (var id in _titles.Keys.Where(id => !s.Groups.Any(g => g.Id == id)).ToList())
            if (_titles.Remove(id, out var t)) t.Close();
        foreach (var d in Config.Drawers)
            if (s.Drawers.TryGetValue(d.Id, out var v)) { d.Bounds = v.Bounds; if (WindowOf(d.Id) is { } w) w.Vm.Collapsed = v.Collapsed; }
        LayoutAll();
    }
}
