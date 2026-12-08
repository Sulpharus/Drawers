using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Drawers.Core;
using Drawers.Interop;
using Drawers.Services;

namespace Drawers.Views;

/// <summary>A glass drawer widget attached to the desktop layer.</summary>
public partial class DrawerWindow : Window, IDesktopWidget
{
    public const string DragFormat = "Drawers.ItemRef";
    public const double TitleHeight = 34;
    static readonly int TaskbarCreated = (int)Native.RegisterWindowMessage("TaskbarCreated");

    public DrawerViewModel Vm { get; }
    readonly DrawerManager _manager;
    readonly ImageBrush _backdrop = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
    IntPtr _hwnd;
    Point _downPoint;
    ItemViewModel? _downItem;
    bool _dragStarted;
    bool Movable => _manager.CanMove(_manager.UnitOf(this));
    bool InStack => _manager.GroupOf(Vm.Model) is not null;

    public IntPtr Handle => _hwnd;

    /// <summary>Positioning is decided by the manager (screen bounds, neighbours, stacks).</summary>
    public void PlaceAt(int x, int y, int width, int height)
    {
        if (_hwnd == IntPtr.Zero) return;
        Native.SetWindowPos(_hwnd, Native.HWND_BOTTOM, x, y, width, height, Native.SWP_NOACTIVATE);
        UpdateBackdrop();
    }

    public DrawerWindow(DrawerViewModel vm, DrawerManager manager)
    {
        Vm = vm;
        _manager = manager;
        InitializeComponent();
        DataContext = vm;
        Backdrop.Fill = _backdrop;
        ApplyLayoutTemplate();
        UpdateChrome();
        ApplyTransparency();

        vm.PropertyChanged += OnVmChanged;
        vm.Items.CollectionChanged += (_, _) => EmptyHint.Visibility = vm.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Visibility = vm.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        App.Current.Wallpaper.Changed += OnWallpaperChanged;

        LocationChanged += (_, _) => UpdateBackdrop();
        SizeChanged += (_, _) => UpdateBackdrop();
        MouseEnter += (_, _) => Fade(AddButton, 1);
        MouseLeave += (_, _) => Fade(AddButton, 0);

        TitleBar.MouseLeftButtonDown += OnTitleDown;
        // Empty space inside the drawer is a drag handle too (items keep click-to-launch).
        Body.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler(OnBodyDown), handledEventsToo: true);
        MouseRightButtonUp += OnRightClick;
        ItemsHost.PreviewMouseLeftButtonDown += OnItemsDown;
        ItemsHost.PreviewMouseMove += OnItemsMove;
        ItemsHost.PreviewMouseLeftButtonUp += OnItemsUp;
        _hold.Tick += OnHold;
        PreviewMouseLeftButtonUp += (_, _) => _hold.Stop();
        Root.DragOver += OnDragOver;
        Root.DragLeave += (_, _) => DropGlow.Visibility = Visibility.Collapsed;
        Root.Drop += OnDrop;
    }

    // ── Desktop attachment ────────────────────────────────────────────

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var ex = (long)Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)((ex | Native.WS_EX_TOOLWINDOW) & ~Native.WS_EX_APPWINDOW));
        Native.Round(_hwnd, round: !Vm.Transparent);
        // No Windows 11 outline: it shows as grey edges around the rounded corners (and around invisible drawers).
        int none = Native.DWMWA_COLOR_NONE;
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_BORDER_COLOR, ref none, sizeof(int));
        HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
        Attach();
        _manager.Relayout(this);
    }

    /// <summary>Owned by the desktop window: stays under every app and survives Win+D.</summary>
    public void Attach()
    {
        if (_hwnd == IntPtr.Zero) return;
        Native.SetWindowLongPtr(_hwnd, Native.GWLP_HWNDPARENT, Native.DesktopWindow());
        Native.SetWindowPos(_hwnd, Native.HWND_BOTTOM, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    double Scale => _hwnd == IntPtr.Zero ? 1 : Native.GetDpiForWindow(_hwnd) / 96.0;
    int GridPx => Math.Max(1, (int)Math.Round(App.Current.Config.Config.Settings.GridSize * Scale));
    int GapPx => (int)Math.Round(8 * Scale);

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        switch (msg)
        {
            case Native.WM_WINDOWPOSCHANGING:
            {
                var wp = Marshal.PtrToStructure<WINDOWPOS>(l);
                if ((wp.flags & Native.SWP_NOZORDER) == 0)
                {
                    wp.hwndInsertAfter = Native.HWND_BOTTOM;
                    Marshal.StructureToPtr(wp, l, false);
                }
                break;
            }
            case Native.WM_MOVING:
                SnapMoving(l);
                handled = true;
                return (IntPtr)1;
            case Native.WM_SIZING:
            {
                SnapSizing((int)w, l);
                var r = _manager.ConstrainSizing(this, Marshal.PtrToStructure<RECT>(l));
                Marshal.StructureToPtr(r, l, false);
                handled = true;
                return (IntPtr)1;
            }
            case Native.WM_EXITSIZEMOVE:
                _manager.EndSizing(this);
                break;
            case Native.WM_SYSCOMMAND:
                int sc = (int)w & Native.SC_MASK;
                if (sc is Native.SC_MAXIMIZE or Native.SC_MINIMIZE) handled = true;
                break;
            case Native.WM_SETTINGCHANGE:
                if ((int)w == Native.SPI_SETDESKWALLPAPER) App.Current.RefreshWallpaperSoon();
                break;
            case Native.WM_DISPLAYCHANGE:
                App.Current.RefreshWallpaperSoon();
                Dispatcher.BeginInvoke(() => _manager.Relayout(this));
                break;
            default:
                if (msg == TaskbarCreated) Dispatcher.BeginInvoke(Attach); // Explorer restarted
                break;
        }
        return IntPtr.Zero;
    }

    void SnapMoving(IntPtr l)
    {
        var r = Marshal.PtrToStructure<RECT>(l);
        var work = Native.WorkAreaFor(r);
        int w = r.Width, h = r.Height, g = GridPx;
        r.Left = Snapping.Snap(r.Left, g, work.Left);
        r.Top = Snapping.Snap(r.Top, g, work.Top);
        r.Right = r.Left + w;
        r.Bottom = r.Top + h;
        Marshal.StructureToPtr(r, l, false);
    }

    void SnapSizing(int edge, IntPtr l)
    {
        var r = Marshal.PtrToStructure<RECT>(l);
        var work = Native.WorkAreaFor(r);
        int g = GridPx, gap = Vm.Transparent ? 0 : GapPx; // transparent drawers may sit edge to edge
        int minW = (int)(168 * Scale), minH = (int)(96 * Scale);
        if (edge is Native.WMSZ_LEFT or Native.WMSZ_TOPLEFT or Native.WMSZ_BOTTOMLEFT)
            r.Left = Math.Min(Snapping.Snap(r.Left, g, work.Left), r.Right - minW);
        if (edge is Native.WMSZ_RIGHT or Native.WMSZ_TOPRIGHT or Native.WMSZ_BOTTOMRIGHT)
            r.Right = Math.Max(Snapping.Snap(r.Right + gap, g, work.Left) - gap, r.Left + minW);
        if (edge is Native.WMSZ_TOP or Native.WMSZ_TOPLEFT or Native.WMSZ_TOPRIGHT)
            r.Top = Math.Min(Snapping.Snap(r.Top, g, work.Top), r.Bottom - minH);
        if (edge is Native.WMSZ_BOTTOM or Native.WMSZ_BOTTOMLEFT or Native.WMSZ_BOTTOMRIGHT)
            r.Bottom = Math.Max(Snapping.Snap(r.Bottom + gap, g, work.Top) - gap, r.Top + minH);
        Marshal.StructureToPtr(r, l, false);
    }

    // ── Glass ─────────────────────────────────────────────────────────

    void OnWallpaperChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(UpdateBackdrop);

    void UpdateBackdrop()
    {
        var wp = App.Current.Wallpaper;
        if (wp.Blurred is null || _hwnd == IntPtr.Zero || !Native.GetWindowRect(_hwnd, out var r))
        {
            _backdrop.ImageSource = null;
            return;
        }
        double s = WallpaperService.Scale;
        _backdrop.ImageSource = wp.Blurred;
        _backdrop.Viewbox = new Rect((r.Left - wp.Virtual.Left) * s, (r.Top - wp.Virtual.Top) * s, r.Width * s, r.Height * s);
    }

    // ── View-model reactions ──────────────────────────────────────────

    void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DrawerViewModel.Layout): ApplyLayoutTemplate(); break;
            case nameof(DrawerViewModel.Collapsed): UpdateChrome(); ApplyTransparency(); _manager.Relayout(this); break;
            case nameof(DrawerViewModel.Locked): UpdateChrome(); break;
            case nameof(DrawerViewModel.Transparent): Dispatcher.BeginInvoke(() => _manager.Rebuild(this)); break;
            // A transparent drawer's height follows its icons.
            case nameof(DrawerViewModel.Count) or nameof(DrawerViewModel.Metrics) or nameof(DrawerViewModel.Layout) or nameof(DrawerViewModel.Align)
                when Vm.Transparent:
                Dispatcher.BeginInvoke(() => _manager.Relayout(this));
                break;
        }
    }

    /// <summary>Window height (physical px) that holds every icon at <paramref name="widthPx"/>, for transparent drawers.</summary>
    public int FitHeightPx(int widthPx, double scale)
    {
        if (Vm.Items.Count == 0) return (int)Math.Ceiling(96 * scale); // room for the "drop here" hint
        var (_, height) = LayoutEngine.Arrange(Vm.Layout, Vm.Items.Count, widthPx / scale, Vm.Metrics, Vm.Align);
        return (int)Math.Ceiling(height * scale);
    }

    /// <summary>
    /// Transparent mode is a per-pixel-alpha (layered) window, which can only be chosen at creation:
    /// the manager rebuilds the window when the setting flips. The background is alpha 1/255 —
    /// invisible, but still hit-testable, so a right-click anywhere inside the drawer reaches us.
    /// </summary>
    void ApplyTransparency()
    {
        bool t = Vm.Transparent;
        if (t && _hwnd == IntPtr.Zero) // only possible before the window exists (it is rebuilt when this flips)
        {
            AllowsTransparency = true;
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        }
        var layer = t ? Visibility.Collapsed : Visibility.Visible;
        Backdrop.Visibility = TintLayer.Visibility = Highlight.Visibility = layer;
        // A rolled-up transparent drawer keeps its title so there is something left to find.
        TitleBar.Visibility = t && !Vm.Collapsed ? Visibility.Collapsed : Visibility.Visible;
    }

    void ApplyLayoutTemplate()
    {
        ItemsHost.ItemTemplate = (DataTemplate)Resources[Vm.Layout switch
        {
            DrawerLayout.Honeycomb => "HexTemplate",
            DrawerLayout.List => "ListTemplate",
            _ => "TileTemplate",
        }];
    }

    void UpdateChrome()
    {
        Body.Visibility = Vm.Collapsed ? Visibility.Collapsed : Visibility.Visible;
        ChevronRotate.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(Vm.Collapsed ? -90 : 0, TimeSpan.FromMilliseconds(140)));
        ChevronButton.ToolTip = Vm.Collapsed ? "Unroll" : "Roll up";
        ResizeMode = Vm.Collapsed || !Movable ? ResizeMode.NoResize : ResizeMode.CanResize;
        LockIcon.Visibility = Movable ? Visibility.Collapsed : Visibility.Visible;
        TitleBar.Cursor = Movable ? Cursors.SizeAll : null;
        TitleBar.ToolTip = InStack
            ? (Vm.Collapsed ? "Click to open" : null)
            : Vm.Collapsed ? "Double-click to unroll" : Movable ? "Drag to move · double-click to roll up" : "Double-click to roll up";
    }

    public void OnLockChanged() => UpdateChrome();

    static void Fade(UIElement el, double to) =>
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(140)));

    // ── Title bar ─────────────────────────────────────────────────────

    void OnTitleDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            if (!InStack) _manager.ToggleRolledUp(this); // in a stack the first click already opened it
            return;
        }
        _moveFromTitle = true;
        if (!BeginMove(e)) _manager.TitleClicked(this); // locked: still opens within its stack
    }

    void OnChevronDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true; // not a drag, not a title double-click
        _manager.ToggleRolledUp(this);
    }

    void OnBodyDown(object sender, MouseButtonEventArgs e)
    {
        if (ItemAt(e.OriginalSource) is not null || e.OriginalSource is System.Windows.Controls.Primitives.Thumb) return;
        _moveFromTitle = false;
        if (e.ClickCount != 1) return;
        if (Vm.Transparent) StartHold(); // invisible: a plain click shouldn't grab it, holding does
        else BeginMove(e);
    }

    // ── Invisible drawers: hold anywhere (icons included) for 0.2 s to move them ──
    readonly System.Windows.Threading.DispatcherTimer _hold = new() { Interval = TimeSpan.FromMilliseconds(200) };
    Brush? _restingBackground;

    void StartHold()
    {
        if (!Vm.Transparent || !_manager.CanMove(_manager.UnitOf(this))) return;
        _hold.Stop();
        _hold.Start();
    }

    void OnHold(object? sender, EventArgs e)
    {
        _hold.Stop();
        if (Mouse.LeftButton != MouseButtonState.Pressed || _moving) return;
        // The press becomes a move: no launch on release, no icon drag.
        _downItem = null;
        _dragStarted = true;
        _moveFromTitle = false;
        if (!StartMoving()) return;
        // Show the drawer's outline while it moves, so there is something to place.
        _restingBackground = Background;
        Background = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
        Cursor = Cursors.SizeAll;
    }

    void EndMoveMode()
    {
        if (_restingBackground is null) return;
        Background = _restingBackground;
        _restingBackground = null;
        Cursor = null;
    }

    // Own move loop instead of DragMove: the system loop fights a bottom-most, desktop-owned window.
    // The manager moves the whole unit (a drawer or its stack), snapped, on screen and clear of others.
    bool _moving, _moveFromTitle;
    POINT _moveCursor;

    bool BeginMove(MouseButtonEventArgs e)
    {
        e.Handled = StartMoving();
        return e.Handled;
    }

    bool StartMoving()
    {
        if (!Native.GetCursorPos(out _moveCursor) || !_manager.BeginDrag(_manager.UnitOf(this))) return false;
        _moving = CaptureMouse();
        if (!_moving) _manager.EndDrag();
        return _moving;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_moving && Native.GetCursorPos(out var p)) _manager.DragBy(p.X - _moveCursor.X, p.Y - _moveCursor.Y);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_moving) ReleaseMouseCapture(); // → OnLostMouseCapture ends the move
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_moving) return;
        _moving = false;
        EndMoveMode();
        // No movement = a click: on a stacked drawer's title that opens it and rolls up the rest.
        if (!_manager.EndDrag() && _moveFromTitle) _manager.TitleClicked(this);
    }

    void OnAddClick(object sender, RoutedEventArgs e) => _manager.OpenPicker(Vm);

    // ── Items: click to launch, drag to reorder / move ────────────────

    static ItemViewModel? ItemAt(object source)
    {
        for (var d = source as DependencyObject; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is FrameworkElement { DataContext: ItemViewModel vm }) return vm;
        return null;
    }

    void OnItemsDown(object sender, MouseButtonEventArgs e)
    {
        _downItem = ItemAt(e.OriginalSource);
        _downPoint = e.GetPosition(this);
        _dragStarted = false;
        if (_downItem is not null && e.ClickCount == 1) StartHold();
    }

    void OnItemsMove(object sender, MouseEventArgs e)
    {
        if (_downItem is null || _dragStarted || e.LeftButton != MouseButtonState.Pressed) return;
        var d = e.GetPosition(this) - _downPoint;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragStarted = true;
        _hold.Stop(); // moved before the hold time: an icon drag, as always
        StartDrag(_downItem);
        _downItem = null;
    }

    void OnItemsUp(object sender, MouseButtonEventArgs e)
    {
        var item = ItemAt(e.OriginalSource);
        if (item is not null && item == _downItem && !_dragStarted) Launch(item, asAdmin: false);
        _downItem = null;
    }

    void Launch(ItemViewModel item, bool asAdmin)
    {
        var container = ItemsHost.ItemContainerGenerator.ContainerFromItem(item) as UIElement;
        container?.BeginAnimation(OpacityProperty, new DoubleAnimation(0.45, 1, TimeSpan.FromMilliseconds(380)));
        _manager.Launch(Vm, item, asAdmin);
    }

    void StartDrag(ItemViewModel item)
    {
        var data = new DataObject();
        data.SetData(DragFormat, $"{Vm.Model.Id}|{item.Model.Id}");
        var m = item.Model;
        if (m.Kind is ItemKind.File or ItemKind.Folder && (File.Exists(m.Target) || Directory.Exists(m.Target)))
            data.SetData(DataFormats.FileDrop, new[] { m.Target });
        else if (m.Kind == ItemKind.Website)
            data.SetData(DataFormats.UnicodeText, m.Target);

        var result = DragDrop.DoDragDrop(this, data, DragDropEffects.Move | DragDropEffects.Copy | DragDropEffects.Link);

        // Dragged out to Explorer as a move: the file left, so the item goes too.
        if (result == DragDropEffects.Move && Vm.Items.Contains(item) && m.Kind is ItemKind.File or ItemKind.Folder
            && !File.Exists(m.Target) && !Directory.Exists(m.Target))
        {
            App.Current.Rules.Ignore(System.IO.Path.Combine(AppPaths.UserDesktop, System.IO.Path.GetFileName(m.Target)));
            Vm.Remove(item);
        }
    }

    DrawerItemsPanel? ItemsPanel => FindChild<DrawerItemsPanel>(ItemsHost);

    static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var c = VisualTreeHelper.GetChild(parent, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } found) return found;
        }
        return null;
    }

    void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move
            : e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy
            : DropData.TryGetUrl(e.Data, out _) ? DragDropEffects.Link
            : DragDropEffects.None;
        DropGlow.Visibility = e.Effects == DragDropEffects.None || Vm.Collapsed ? Visibility.Collapsed : Visibility.Visible;
        e.Handled = true;
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        DropGlow.Visibility = Visibility.Collapsed;
        int index = Vm.Collapsed || ItemsPanel is not { } panel ? Vm.Items.Count : panel.InsertIndexAt(e.GetPosition(panel));
        try
        {
            if (e.Data.GetData(DragFormat) is string reference)
            {
                var parts = reference.Split('|');
                _manager.MoveItem(Guid.Parse(parts[0]), Guid.Parse(parts[1]), Vm, index);
                e.Effects = DragDropEffects.Move;
            }
            else if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            {
                _manager.Add(Vm, paths.Select(p => new DrawerManager.AddRequest(Path: p)).ToList(), index);
                e.Effects = DragDropEffects.Copy; // never let Explorer delete the source: we moved it ourselves
            }
            else if (DropData.TryGetUrl(e.Data, out var url))
            {
                _manager.AddWebsite(Vm, url, null, index);
                e.Effects = DragDropEffects.Link;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Drop", ex);
            Dialogs.Error(ex.Message);
        }
        e.Handled = true;
    }

    // ── Context menus ─────────────────────────────────────────────────

    void OnRightClick(object sender, MouseButtonEventArgs e)
    {
        var item = ItemAt(e.OriginalSource);
        var menu = item is null ? DrawerMenu() : ItemMenu(item);
        menu.PlacementTarget = this;
        menu.IsOpen = true;
        e.Handled = true;
    }

    static MenuItem Mi(string header, Action click, bool isChecked = false, bool enabled = true)
    {
        var mi = new MenuItem { Header = header, IsChecked = isChecked, IsEnabled = enabled };
        mi.Click += (_, _) => click();
        return mi;
    }

    static MenuItem Sub<T>(string header, T current, IEnumerable<(string Label, T Value)> options, Action<T> set)
    {
        var parent = new MenuItem { Header = header };
        foreach (var (label, value) in options)
            parent.Items.Add(Mi(label, () => set(value), EqualityComparer<T>.Default.Equals(value, current)));
        return parent;
    }

    ContextMenu ItemMenu(ItemViewModel item)
    {
        var m = item.Model;
        var menu = new ContextMenu();
        menu.Items.Add(Mi("Open", () => Launch(item, false)));
        if (Launcher.CanRunAsAdmin(m)) menu.Items.Add(Mi("Run as administrator", () => Launch(item, true)));
        if (Launcher.LocationOf(m) is { } loc && (File.Exists(loc) || Directory.Exists(loc)))
            menu.Items.Add(Mi("Open file location", () => Launcher.ShowInExplorer(loc)));
        menu.Items.Add(Mi("Rename…", () =>
        {
            if (Dialogs.Prompt("Rename", "Name", item.Name) is { Length: > 0 } name) { item.Rename(name); Vm.Touch(); }
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi(m.IsMovedFromDesktop ? "Remove (put back on Desktop)" : "Remove from drawer", () => _manager.RemoveItem(Vm, item)));
        if (Vm.Transparent)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Mi("Show drawer background", () => Vm.Transparent = false));
        }
        return menu;
    }

    static readonly (string Label, string? Hex)[] Tints =
    {
        ("None", null), ("Blue", "#FF2F7FD6"), ("Teal", "#FF14A3A3"), ("Green", "#FF2E9E4F"), ("Amber", "#FFD69A2F"),
        ("Orange", "#FFE0662F"), ("Red", "#FFD64545"), ("Pink", "#FFD6458E"), ("Purple", "#FF8455D6"), ("Graphite", "#FF5A6070"),
    };

    ContextMenu DrawerMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(Mi("Add items…", () => _manager.OpenPicker(Vm)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Sub("Layout", Vm.Layout, new[] { ("Grid", DrawerLayout.Grid), ("Honeycomb", DrawerLayout.Honeycomb), ("List", DrawerLayout.List), ("Compact", DrawerLayout.Compact) }, v => Vm.Layout = v));
        menu.Items.Add(Sub("Icon shape", Vm.Shape, new[] { ("Original", IconShape.Original), ("Squircle", IconShape.Squircle), ("Circle", IconShape.Circle), ("Hexagon", IconShape.Hexagon) }, v => Vm.Shape = v));
        menu.Items.Add(Sub("Icon size", Vm.Size, new[] { ("Small", IconSize.Small), ("Medium", IconSize.Medium), ("Large", IconSize.Large) }, v => Vm.Size = v));
        var align = Sub("Align icons", Vm.Align, new[] { ("Left", ItemAlignment.Left), ("Center", ItemAlignment.Center), ("Right", ItemAlignment.Right) }, v => Vm.Align = v);
        align.IsEnabled = Vm.Layout != DrawerLayout.List;
        menu.Items.Add(align);
        menu.Items.Add(Sub("Sort by", Vm.Sort, new[] { ("Manual", SortMode.Manual), ("Name", SortMode.Name), ("Type", SortMode.Kind), ("Most used", SortMode.MostUsed) }, v => Vm.Sort = v));
        menu.Items.Add(Mi("Show labels", () => Vm.ShowLabels = !Vm.ShowLabels, Vm.ShowLabels, Vm.Layout == DrawerLayout.Grid));
        menu.Items.Add(Mi("Extended settings…", () =>
        {
            var before = Vm.Tuning;
            if (!Dialogs.Tuning(Vm.Layout.ToString(), Vm.Layout == DrawerLayout.List, before, Vm.MetricsWith, t => Vm.Tuning = t, this))
                Vm.Tuning = before;
        }));

        var tint = new MenuItem { Header = "Colour" };
        foreach (var (label, hex) in Tints)
        {
            var mi = Mi(label, () => Vm.Tint = hex, Vm.Tint == hex);
            if (hex is not null)
                mi.Icon = new Ellipse { Width = 12, Height = 12, Fill = (Brush)new BrushConverter().ConvertFromString(hex)! };
            tint.Items.Add(mi);
        }
        menu.Items.Add(tint);
        if (!InStack) menu.Items.Add(Mi("Transparent (icons only)", () => Vm.Transparent = !Vm.Transparent, Vm.Transparent));
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("Rename…", () =>
        {
            if (Dialogs.Prompt("Rename drawer", "Name", Vm.Title) is { Length: > 0 } name) Vm.Title = name;
        }));
        int broken = Vm.Items.Count(i => i.IsBroken);
        menu.Items.Add(Mi(broken > 0 ? $"Clear broken links ({broken})…" : "Clear broken links", () => _manager.ClearBrokenLinks(Vm), enabled: broken > 0));
        menu.Items.Add(Mi(Vm.Collapsed ? "Unroll" : "Roll up", () => _manager.ToggleRolledUp(this)));
        menu.Items.Add(Mi("Lock position", () => { Vm.Locked = !Vm.Locked; _manager.LockChanged(); }, Vm.Locked, !App.Current.Config.Config.Settings.LockLayout));
        menu.Items.Add(StackMenu());
        if (Vm.Model.StorageFolder is { } folder && Directory.Exists(System.IO.Path.Combine(AppPaths.Storage, folder)))
            menu.Items.Add(Mi("Open drawer folder", () => Launcher.OpenFolder(System.IO.Path.Combine(AppPaths.Storage, folder))));
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("New drawer…", () => _manager.NewDrawer(Vm.Model.Bounds)));
        menu.Items.Add(Mi("Tidy up Desktop…", () => _manager.TidyDesktop()));
        menu.Items.Add(Mi("Sorting rules…", () => _manager.OpenRules()));
        menu.Items.Add(Mi("Delete drawer…", () => _manager.DeleteDrawer(Vm)));
        return menu;
    }

    /// <summary>Join with… / stack options. Stacked drawers share a width and open one at a time.</summary>
    MenuItem StackMenu()
    {
        var stack = new MenuItem { Header = "Stack" };
        var join = new MenuItem { Header = "Join with" };
        foreach (var (label, target) in _manager.JoinTargets(this))
            join.Items.Add(Mi(label, () => _manager.Join(this, target)));
        join.IsEnabled = join.Items.Count > 0;
        stack.Items.Add(join);

        if (_manager.GroupOf(Vm.Model) is { } g)
        {
            int i = g.Members.IndexOf(Vm.Model.Id);
            stack.Items.Add(Mi("Move up", () => _manager.MoveInGroup(this, -1), enabled: i > 0));
            stack.Items.Add(Mi("Move down", () => _manager.MoveInGroup(this, 1), enabled: i < g.Members.Count - 1));
            stack.Items.Add(new Separator());
            stack.Items.Add(Mi(string.IsNullOrWhiteSpace(g.Title) ? "Add stack title…" : "Change stack title…", () => _manager.SetGroupTitle(g)));
            stack.Items.Add(Mi("Leave stack", () => _manager.Leave(this)));
            stack.Items.Add(Mi("Split whole stack", () => _manager.Ungroup(g)));
        }
        return stack;
    }

    protected override void OnClosed(EventArgs e)
    {
        App.Current.Wallpaper.Changed -= OnWallpaperChanged;
        Vm.PropertyChanged -= OnVmChanged;
        base.OnClosed(e);
    }
}
