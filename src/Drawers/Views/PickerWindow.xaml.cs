using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Drawers.Core;
using Drawers.Services;
using Microsoft.Win32;

namespace Drawers.Views;

/// <summary>One pickable row: an installed app or something lying on the Desktop.</summary>
public partial class AppRow : ObservableObject
{
    public AppEntry? Entry { get; }
    public string? Path { get; }
    [ObservableProperty] ImageSource? _icon;
    [ObservableProperty] Color _plate = Color.FromRgb(70, 80, 100);

    public AppRow(AppEntry entry) { Entry = entry; Name = entry.Name; Kind = entry.KindLabel; }

    public AppRow(string path)
    {
        Path = path;
        Name = DesktopFiles.DisplayName(path);
        var file = System.IO.Path.GetFileName(path);
        Kind = DesktopCategories.Classify(file, Directory.Exists(path)) switch
        {
            DesktopCategories.Apps => "Shortcut",
            DesktopCategories.Folders => "Folder",
            DesktopCategories.Documents => "Document",
            DesktopCategories.Pictures => "Picture",
            DesktopCategories.Media => "Media",
            DesktopCategories.Archives => "Archive",
            _ => System.IO.Path.GetExtension(file).TrimStart('.').ToUpperInvariant() is { Length: > 0 } ext ? ext + " file" : "File",
        };
    }

    public string Name { get; }
    public string Kind { get; }
    public string Target => Entry?.ParsingName ?? Path!;
    public string Glyph => Name.Length > 0 ? char.ToUpperInvariant(Name[0]).ToString() : "?";
    /// <summary>Titles of the drawers that already hold this, e.g. "Apps, Games"; null when unsorted.</summary>
    public string? InDrawers { get; init; }
    public string Detail => InDrawers is null ? Kind : "In " + InDrawers;
}

/// <summary>"Add to drawer" picker: installed apps, Desktop items, websites, files.</summary>
public partial class PickerWindow : Window
{
    enum Filter { Unsorted, All, Sorted }
    enum Order { NameAsc, NameDesc, Type }

    // Remembered while the app runs, so the picker reopens the way it was left.
    static Filter _filter = Filter.Unsorted;
    static Order _order = Order.NameAsc;

    readonly DrawerViewModel _drawer;
    readonly DrawerManager _manager;
    readonly Dictionary<string, string> _elsewhere;
    List<AppRow> _apps = new(), _desktop = new();
    List<AppRow> _visible = new();
    readonly HashSet<AppRow> _selected = new();

    public PickerWindow(DrawerViewModel drawer, DrawerManager manager)
    {
        _drawer = drawer;
        _manager = manager;
        // target → titles of the other drawers that contain it
        _elsewhere = manager.Drawers.Where(d => d != drawer)
            .SelectMany(d => d.Model.Items.Select(i => (i.Target, d.Title)))
            .GroupBy(x => x.Target, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => string.Join(", ", g.Select(x => x.Title).Distinct()), StringComparer.OrdinalIgnoreCase);
        InitializeComponent();
        Glass.Apply(this);
        Heading.Text = $"Add to “{drawer.Title}”";
        (_filter switch { Filter.All => FilterAll, Filter.Sorted => FilterSorted, _ => FilterUnsorted }).IsChecked = true;
        UpdateSortButton();
        Loaded += async (_, _) => await LoadApps();
        UpdateButton();
    }

    bool OnDesktopTab => DesktopTab.IsChecked == true;
    List<AppRow> Source => OnDesktopTab ? _desktop : _apps;

    async Task LoadApps()
    {
        Status.Text = "Loading apps…";
        var apps = await App.Current.Apps.GetAppsAsync();
        var mine = new HashSet<string>(_drawer.Model.Items.Select(i => i.Target), StringComparer.OrdinalIgnoreCase);
        _apps = apps.Where(a => !mine.Contains(a.ParsingName))
            .Select(a => new AppRow(a) { InDrawers = _elsewhere.GetValueOrDefault(a.ParsingName) }).ToList();
        _desktop = DesktopEntries().Where(p => !mine.Contains(p))
            .Select(p => new AppRow(p) { InDrawers = _elsewhere.GetValueOrDefault(p) }).ToList();
        ApplyFilter();
        Search.Focus();
        foreach (var row in _apps.Concat(_desktop))
        {
            if (!IsLoaded) break;
            var path = row.Entry is not null ? @"shell:AppsFolder\" + row.Entry.ParsingName : row.Path!;
            var r = await App.Current.Icons.GetForShellPath(path, false);
            if (r is not null) { row.Icon = r.Image; row.Plate = r.Dominant; }
        }
    }

    /// <summary>Everything on the user's and the shared (Public) Desktop.</summary>
    static IEnumerable<string> DesktopEntries()
    {
        foreach (var dir in new[] { AppPaths.UserDesktop, Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) })
        {
            IEnumerable<string> entries;
            try { entries = Directory.Exists(dir) ? Directory.EnumerateFileSystemEntries(dir).ToList() : Enumerable.Empty<string>(); }
            catch { continue; }
            foreach (var p in entries)
            {
                if (FileNaming.IsTempOrSystem(System.IO.Path.GetFileName(p))) continue;
                try { if ((File.GetAttributes(p) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue; }
                catch { continue; }
                yield return p;
            }
        }
    }

    void ApplyFilter()
    {
        if (Search is null || AppList is null) return; // during InitializeComponent
        var q = Search.Text.Trim();
        IEnumerable<AppRow> rows = Source;
        if (q.Length > 0) rows = rows.Where(r => r.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        rows = _filter switch
        {
            Filter.Unsorted => rows.Where(r => r.InDrawers is null),
            Filter.Sorted => rows.Where(r => r.InDrawers is not null),
            _ => rows,
        };
        var byName = StringComparer.CurrentCultureIgnoreCase;
        rows = _order switch
        {
            Order.NameDesc => rows.OrderByDescending(r => r.Name, byName),
            Order.Type => rows.OrderBy(r => r.Kind, byName).ThenBy(r => r.Name, byName),
            _ => rows.OrderBy(r => r.Name, byName),
        };
        _visible = rows.ToList();

        AppList.SelectionChanged -= OnSelectionChanged;
        AppList.ItemsSource = _visible;
        foreach (var row in _visible.Where(_selected.Contains)) AppList.SelectedItems.Add(row);
        AppList.SelectionChanged += OnSelectionChanged;
        UpdateButton();
    }

    void OnSearch(object sender, TextChangedEventArgs e) => ApplyFilter();

    void OnFilter(object sender, RoutedEventArgs e)
    {
        if (FilterAll is null || FilterSorted is null) return; // during InitializeComponent
        _filter = FilterAll.IsChecked == true ? Filter.All : FilterSorted.IsChecked == true ? Filter.Sorted : Filter.Unsorted;
        ApplyFilter();
    }

    static string OrderLabel(Order o) => o switch { Order.NameDesc => "Name Z–A", Order.Type => "Type", _ => "Name A–Z" };

    void UpdateSortButton() => SortButton.Content = $"Sort: {OrderLabel(_order)} ▾";

    void OnSortClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SortButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var o in Enum.GetValues<Order>())
        {
            var mi = new MenuItem { Header = OrderLabel(o), IsChecked = o == _order };
            mi.Click += (_, _) => { _order = o; UpdateSortButton(); ApplyFilter(); };
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    void OnSelectAll(object sender, RoutedEventArgs e)
    {
        if (_visible.Count > 0 && _visible.All(_selected.Contains)) AppList.UnselectAll();
        else AppList.SelectAll();
    }

    void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (AppRow r in e.AddedItems) _selected.Add(r);
        foreach (AppRow r in e.RemovedItems) _selected.Remove(r);
        UpdateButton();
    }

    void OnTab(object sender, RoutedEventArgs e)
    {
        if (AppsPane is null) return; // during InitializeComponent
        bool list = AppsTab.IsChecked == true || OnDesktopTab;
        AppsPane.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        WebPane.Visibility = WebTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        FilesPane.Visibility = FilesTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AddButton.Visibility = FilesTab.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
        if (list) { ApplyFilter(); Search.Focus(); }
        if (WebTab.IsChecked == true) UrlBox.Focus();
        UpdateButton();
    }

    void OnUrlChanged(object sender, TextChangedEventArgs e) => UpdateButton();

    void UpdateButton()
    {
        if (AddButton is null || SelectAllButton is null) return;
        if (WebTab.IsChecked == true)
        {
            AddButton.Content = "Add website";
            AddButton.IsEnabled = UrlHelper.TryNormalize(UrlBox.Text, out _);
            return;
        }
        AddButton.Content = _selected.Count > 0 ? $"Add {_selected.Count}" : "Add";
        AddButton.IsEnabled = _selected.Count > 0;
        SelectAllButton.Content = _visible.Count > 0 && _visible.All(_selected.Contains) ? "Select none" : "Select all";
        SelectAllButton.IsEnabled = _visible.Count > 0;

        if (Status is null || (_apps.Count == 0 && _desktop.Count == 0)) return;
        int unsorted = Source.Count(r => r.InDrawers is null);
        var what = OnDesktopTab ? "Desktop items" : "apps";
        Status.Text = $"{_visible.Count} shown · {unsorted} of {Source.Count} {what} not in a drawer";
    }

    void OnAdd(object sender, RoutedEventArgs e)
    {
        if (WebTab.IsChecked == true)
        {
            if (!UrlHelper.TryNormalize(UrlBox.Text, out var url)) return;
            var name = UrlName.Text.Trim();
            _manager.AddWebsite(_drawer, url, name.Length > 0 ? name : null);
        }
        else
        {
            // Keep the order the user sees.
            var rows = _apps.Concat(_desktop).Where(_selected.Contains).OrderBy(r => _visible.IndexOf(r) is var i && i < 0 ? int.MaxValue : i);
            _manager.Add(_drawer, rows.Select(r => r.Entry is not null ? new DrawerManager.AddRequest(App: r.Entry) : new DrawerManager.AddRequest(Path: r.Path)).ToList());
        }
        Close();
    }

    void AddPaths(IEnumerable<string> paths)
    {
        int n = _manager.Add(_drawer, paths.Select(p => new DrawerManager.AddRequest(Path: p)).ToList());
        Status.Text = n == 1 ? "Added 1 item" : $"Added {n} items";
    }

    void OnFilesDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddPaths(paths);
    }

    void OnBrowseFiles(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true, Title = "Add files", DereferenceLinks = false };
        if (dlg.ShowDialog(this) == true) AddPaths(dlg.FileNames);
    }

    void OnBrowseFolder(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Multiselect = true, Title = "Add folders" };
        if (dlg.ShowDialog(this) == true) AddPaths(dlg.FolderNames);
    }

    void OnClose(object sender, RoutedEventArgs e) => Close();
}
