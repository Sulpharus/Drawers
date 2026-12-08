using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Drawers.Core;
using Drawers.Interop;

namespace Drawers.Views;

/// <summary>Centered title above a stack of joined drawers; drag it to move the whole stack.</summary>
public sealed class GroupTitleWindow : Window, IDesktopWidget
{
    readonly DrawerGroup _group;
    readonly DrawerManager _manager;
    readonly TextBlock _text;
    IntPtr _hwnd;
    bool _moving;
    POINT _moveCursor;

    public IntPtr Handle => _hwnd;

    public GroupTitleWindow(DrawerGroup group, DrawerManager manager)
    {
        _group = group;
        _manager = manager;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Title = "Drawers stack";
        // Alpha 1/255: invisible, but it still takes the clicks for dragging and the menu.
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        _text = new TextBlock
        {
            FontFamily = (FontFamily)Application.Current.Resources["UiFont"],
            Foreground = (Brush)Application.Current.Resources["Fg"],
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(8, 0, 8, 0),
            Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = 0.8 },
        };
        Content = _text;
        Cursor = Cursors.SizeAll;
        ToolTip = "Drag to move the stack · right-click for options";
        MouseRightButtonUp += OnRightClick;
    }

    public void SetTitle(string title) => _text.Text = title;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var ex = (long)Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)((ex | Native.WS_EX_TOOLWINDOW) & ~Native.WS_EX_APPWINDOW));
        HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
        Attach();
    }

    /// <summary>Same layer as the drawers: owned by the desktop, always at the bottom.</summary>
    public void Attach()
    {
        if (_hwnd == IntPtr.Zero) return;
        Native.SetWindowLongPtr(_hwnd, Native.GWLP_HWNDPARENT, Native.DesktopWindow());
        Native.SetWindowPos(_hwnd, Native.HWND_BOTTOM, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == Native.WM_WINDOWPOSCHANGING)
        {
            var wp = Marshal.PtrToStructure<WINDOWPOS>(l);
            if ((wp.flags & Native.SWP_NOZORDER) == 0)
            {
                wp.hwndInsertAfter = Native.HWND_BOTTOM;
                Marshal.StructureToPtr(wp, l, false);
            }
        }
        return IntPtr.Zero;
    }

    public void PlaceAt(int x, int y, int width, int height)
    {
        if (_hwnd != IntPtr.Zero)
            Native.SetWindowPos(_hwnd, Native.HWND_BOTTOM, x, y, width, height, Native.SWP_NOACTIVATE);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!Native.GetCursorPos(out _moveCursor) || !_manager.BeginDrag(_group)) return;
        _moving = CaptureMouse();
        if (!_moving) _manager.EndDrag();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_moving && Native.GetCursorPos(out var p)) _manager.DragBy(p.X - _moveCursor.X, p.Y - _moveCursor.Y);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_moving) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_moving) return;
        _moving = false;
        _manager.EndDrag();
    }

    void OnRightClick(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = this };
        MenuItem Item(string header, Action click)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => click();
            menu.Items.Add(mi);
            return mi;
        }
        Item("Change stack title…", () => _manager.SetGroupTitle(_group));
        Item("Remove stack title", () => { _group.Title = null; _manager.Relayout(_group); });
        menu.Items.Add(new Separator());
        Item("Split whole stack", () => _manager.Ungroup(_group));
        menu.IsOpen = true;
        e.Handled = true;
    }
}
