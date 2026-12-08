using System.Text.Json.Serialization;

namespace Drawers.Core;

public enum ItemKind { App, File, Folder, Website }
public enum DrawerLayout { Grid, Honeycomb, List, Compact }
public enum IconShape { Original, Squircle, Circle, Hexagon }
public enum IconSize { Small, Medium, Large }
public enum SortMode { Manual, Name, Kind, MostUsed }
public enum ItemAlignment { Left, Center, Right }

public sealed class DrawerItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ItemKind Kind { get; set; }
    public string Name { get; set; } = "";
    /// <summary>App: AppsFolder parsing name (AUMID or path). File/Folder: full path. Website: URL.</summary>
    public string Target { get; set; } = "";
    /// <summary>Set when the file was moved here from the Desktop; "remove" moves it back.</summary>
    public string? OriginalPath { get; set; }
    public int LaunchCount { get; set; }
    public DateTime? LastLaunched { get; set; }

    [JsonIgnore] public bool IsMovedFromDesktop => OriginalPath is not null;
}

/// <summary>Rectangle in physical (device) pixels of the virtual screen.</summary>
public record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

public sealed class Drawer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "New drawer";
    public PixelRect Bounds { get; set; } = new(96, 96, 480, 336);
    public bool Collapsed { get; set; }
    /// <summary>Position and size locked (right-click → Lock position).</summary>
    public bool Locked { get; set; }
    /// <summary>No glass or title bar: only the icons show (right-click inside to undo).</summary>
    public bool Transparent { get; set; }
    /// <summary>Tint as #AARRGGBB, null = neutral glass.</summary>
    public string? Tint { get; set; }
    public DrawerLayout Layout { get; set; } = DrawerLayout.Grid;
    public IconShape Shape { get; set; } = IconShape.Original;
    public IconSize Size { get; set; } = IconSize.Medium;
    public bool ShowLabels { get; set; } = true;
    public SortMode Sort { get; set; } = SortMode.Manual;
    /// <summary>Which edge the icon rows hug (Grid, Compact, Honeycomb).</summary>
    public ItemAlignment Align { get; set; } = ItemAlignment.Center;
    /// <summary>Extended settings: exact pixel sizes; null = use the layout's defaults.</summary>
    public LayoutTuning? Tuning { get; set; }
    /// <summary>Folder name under %USERPROFILE%\Drawers that holds files moved from the Desktop.</summary>
    public string? StorageFolder { get; set; }
    public List<DrawerItem> Items { get; set; } = new();
}

/// <summary>Per-drawer pixel overrides for the layout; each null value falls back to the layout default.</summary>
public sealed record LayoutTuning
{
    public double? Icon { get; init; }
    public double? CellWidth { get; init; }
    public double? CellHeight { get; init; }
    public double? GapX { get; init; }
    public double? GapY { get; init; }
    public double? Padding { get; init; }

    [JsonIgnore] public bool IsEmpty => this == new LayoutTuning();
}

/// <summary>Drawers joined into one vertical stack (same width); only one is open at a time.</summary>
public sealed class DrawerGroup
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Centered title above the top drawer; null or empty = none.</summary>
    public string? Title { get; set; }
    /// <summary>Drawer ids, top to bottom.</summary>
    public List<Guid> Members { get; set; } = new();
    /// <summary>The open member; null = all rolled up.</summary>
    public Guid? Open { get; set; }
}

public sealed class SortRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public bool Enabled { get; set; } = true;
    /// <summary>Glob patterns separated by ';' or ',' e.g. "*.pdf; *.docx".</summary>
    public string Patterns { get; set; } = "*";
    public string SourceFolder { get; set; } = "";
    public Guid TargetDrawerId { get; set; }
}

public sealed class AppSettings
{
    /// <summary>Desktop snap grid in DIPs.</summary>
    public int GridSize { get; set; } = 24;
    public bool LockLayout { get; set; }
    public bool StartWithWindows { get; set; }
    /// <summary>Hash of settings found from another copy of Drawers that the user already answered about.</summary>
    public string? OtherSettingsSeen { get; set; }
}

public sealed class DrawersConfig
{
    public const int CurrentVersion = 2;
    public int Version { get; set; } = CurrentVersion;
    public List<Drawer> Drawers { get; set; } = new();
    public List<SortRule> Rules { get; set; } = new();
    public List<DrawerGroup> Groups { get; set; } = new();
    public AppSettings Settings { get; set; } = new();
}
