using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Drawers.Core;
using Drawers.Services;

namespace Drawers;

public partial class ItemViewModel : ObservableObject
{
    public DrawerItem Model { get; }

    [ObservableProperty] ImageSource? _icon;
    [ObservableProperty] Color _plate = Color.FromRgb(70, 80, 100);
    /// <summary>The file, folder or app it points to is gone (red "!" on the tile; never removed automatically).</summary>
    [ObservableProperty] bool _isBroken;

    partial void OnIsBrokenChanged(bool value) => OnPropertyChanged(nameof(ToolTip));

    public ItemViewModel(DrawerItem model) => Model = model;

    public string Name => Model.Name;
    public string Glyph => string.IsNullOrEmpty(Model.Name) ? "?" : char.ToUpperInvariant(Model.Name[0]).ToString();

    public string Subtitle => Model.Kind switch
    {
        ItemKind.App => AppCatalog.KindOf(Model.Target),
        ItemKind.Website => Uri.TryCreate(Model.Target, UriKind.Absolute, out var u) ? u.Host : "Website",
        ItemKind.Folder => "Folder",
        _ => Path.GetExtension(Model.Target).TrimStart('.').ToUpperInvariant() is { Length: > 0 } ext ? ext + " file" : "File",
    };

    public string ToolTip => (Model.IsMovedFromDesktop ? $"{Name}\n{Subtitle} · from Desktop" : $"{Name}\n{Subtitle}")
        + (IsBroken ? "\n⚠ Broken link: it no longer exists" : "");

    public void Rename(string name)
    {
        Model.Name = name;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Glyph));
        OnPropertyChanged(nameof(ToolTip));
    }

    public async Task LoadIconAsync(IconService icons)
    {
        try
        {
            if (await icons.GetAsync(Model) is { } r)
            {
                Icon = r.Image;
                Plate = r.Dominant;
            }
        }
        catch (Exception ex) { Log.Error("Icon " + Model.Target, ex); }
    }
}

public partial class DrawerViewModel : ObservableObject
{
    readonly ConfigService _config;
    public Drawer Model { get; }
    public ObservableCollection<ItemViewModel> Items { get; } = new();

    public DrawerViewModel(Drawer model, ConfigService config)
    {
        Model = model;
        _config = config;
        foreach (var it in ItemSorter.Sort(model.Items, model.Sort)) Items.Add(new ItemViewModel(it));
        Items.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(Count)); OnPropertyChanged(nameof(IsEmpty)); };
    }

    public int Count => Items.Count;
    public bool IsEmpty => Items.Count == 0;

    public string Title
    {
        get => Model.Title;
        set { if (Model.Title != value) { Model.Title = value; DesktopFiles.RenameStorage(Model); Changed(); } }
    }

    public DrawerLayout Layout { get => Model.Layout; set { Model.Layout = value; Changed(); Derived(); } }
    public IconShape Shape { get => Model.Shape; set { Model.Shape = value; Changed(); Derived(); } }
    public IconSize Size { get => Model.Size; set { Model.Size = value; Changed(); Derived(); } }
    public bool ShowLabels { get => Model.ShowLabels; set { Model.ShowLabels = value; Changed(); Derived(); } }
    public ItemAlignment Align { get => Model.Align; set { Model.Align = value; Changed(); } }

    /// <summary>Extended settings; null or empty = layout defaults.</summary>
    public LayoutTuning? Tuning
    {
        get => Model.Tuning;
        set { Model.Tuning = value is { IsEmpty: false } ? value : null; Changed(); Derived(); }
    }

    public IconShape EffectiveShape => Model.Layout == DrawerLayout.Honeycomb ? IconShape.Hexagon : Model.Shape;
    public LayoutMetrics Metrics => MetricsWith(Model.Tuning);
    public LayoutMetrics MetricsWith(LayoutTuning? tuning) =>
        LayoutMetrics.For(Model.Layout, Model.Size, Model.ShowLabels && Model.Layout == DrawerLayout.Grid, tuning);
    public double IconPx => Metrics.Icon;
    public System.Windows.Visibility LabelVisibility =>
        Model.ShowLabels && Model.Layout == DrawerLayout.Grid ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    void Derived()
    {
        OnPropertyChanged(nameof(EffectiveShape));
        OnPropertyChanged(nameof(Metrics));
        OnPropertyChanged(nameof(IconPx));
        OnPropertyChanged(nameof(LabelVisibility));
    }
    public bool Collapsed { get => Model.Collapsed; set { Model.Collapsed = value; Changed(); } }
    public bool Locked { get => Model.Locked; set { Model.Locked = value; Changed(); } }
    public bool Transparent { get => Model.Transparent; set { Model.Transparent = value; Changed(); } }

    public SortMode Sort
    {
        get => Model.Sort;
        set { Model.Sort = value; Resort(); Changed(); }
    }

    public string? Tint
    {
        get => Model.Tint;
        set { Model.Tint = value; Changed(); OnPropertyChanged(nameof(TintBrush)); OnPropertyChanged(nameof(TitleBrush)); }
    }

    /// <summary>Glass tint over the blurred wallpaper.</summary>
    public Brush TintBrush => Frozen(Model.Tint is { } t ? WithAlpha(Parse(t), 0x40) : Color.FromArgb(0x6B, 0x16, 0x1A, 0x26));
    public Brush TitleBrush => Frozen(Model.Tint is { } t ? WithAlpha(Parse(t), 0x30) : Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));

    static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    void Changed([System.Runtime.CompilerServices.CallerMemberName] string? prop = null)
    {
        OnPropertyChanged(prop);
        _config.Changed();
    }

    /// <summary>Writes the visible order back into the model (manual order is the source of truth).</summary>
    public void SyncModel()
    {
        Model.Items.Clear();
        Model.Items.AddRange(Items.Select(i => i.Model));
        _config.Changed();
    }

    public void Resort()
    {
        var sorted = ItemSorter.Sort(Items.Select(i => i.Model), Model.Sort).ToList();
        for (int target = 0; target < sorted.Count; target++)
        {
            int from = target;
            while (from < Items.Count && Items[from].Model != sorted[target]) from++;
            if (from != target && from < Items.Count) Items.Move(from, target);
        }
    }

    public void Insert(ItemViewModel vm, int index)
    {
        Items.Insert(Math.Clamp(index, 0, Items.Count), vm);
        if (Model.Sort != SortMode.Manual) Resort();
        SyncModel();
    }

    public void Move(ItemViewModel vm, int index)
    {
        int from = Items.IndexOf(vm);
        if (from < 0) return;
        if (index > from) index--;
        index = Math.Clamp(index, 0, Items.Count - 1);
        if (from == index) return;
        Model.Sort = SortMode.Manual;
        OnPropertyChanged(nameof(Sort));
        Items.Move(from, index);
        SyncModel();
    }

    public void Remove(ItemViewModel vm)
    {
        Items.Remove(vm);
        SyncModel();
    }

    public void Touch() => _config.Changed();
}
