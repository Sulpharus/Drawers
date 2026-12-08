using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Drawers.Core;
using Drawers.Interop;

namespace Drawers.Views;

/// <summary>Acrylic (Windows 11) dark backdrop for dialog windows.</summary>
public static class Glass
{
    public static void Apply(Window w)
    {
        w.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            HwndSource.FromHwnd(hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;
            int on = 1, acrylic = 3; // DWMSBT_TRANSIENTWINDOW
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref acrylic, sizeof(int));
            Native.Round(hwnd);
        };
        w.KeyDown += (_, e) => { if (e.Key == Key.Escape) w.Close(); };
    }
}

/// <summary>Small styled prompt / confirm / error dialogs.</summary>
public static class Dialogs
{
    public static string? Prompt(string title, string label, string value)
    {
        var box = new TextBox { Text = value, Style = (Style)Application.Current.Resources["Field"] };
        var w = Build(title, label, box, "Save", cancel: true);
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true ? box.Text.Trim() : null;
    }

    public static bool Confirm(string title, string message, string ok, string cancelText = "Cancel") =>
        Build(title, message, null, ok, cancel: true, cancelText).ShowDialog() == true;

    public static void Error(string message) => Build("Drawers", message, null, "OK", cancel: false).ShowDialog();

    public static void Info(string title, string message) => Build(title, message, null, "OK", cancel: false).ShowDialog();

    /// <summary>Tidy-up confirmation: the plan (one line per drawer) and a "keep sorting" switch.</summary>
    public static bool Tidy(string title, string message, string plan, out bool keepSorted, string cancelText)
    {
        var panel = new StackPanel();
        panel.Children.Add(new Border
        {
            Background = (Brush)Application.Current.Resources["FieldBg"], CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 8),
            Child = new TextBlock { Text = plan, FontSize = 12.5, LineHeight = 20 },
        });
        var keep = new CheckBox
        {
            Content = "Keep new Desktop files sorted automatically", IsChecked = true, Margin = new Thickness(0, 12, 0, 0),
            Style = (Style)Application.Current.Resources["Toggle"],
        };
        panel.Children.Add(keep);
        var w = Build(title, message, panel, "Tidy up", cancel: true, cancelText, width: 420);
        bool ok = w.ShowDialog() == true;
        keepSorted = keep.IsChecked == true;
        return ok;
    }

    sealed record TuningRow(string Label, Func<LayoutTuning, double?> Get, Func<LayoutTuning, double?, LayoutTuning> Set,
        Func<LayoutMetrics, double> Default, double Min, double Max, bool Shown = true);

    /// <summary>
    /// Extended settings: exact pixel sizes for one drawer, previewed live through <paramref name="preview"/>.
    /// Values left at their default follow the layout (e.g. cell width follows the icon size). False = cancelled.
    /// </summary>
    public static bool Tuning(string layoutName, bool list, LayoutTuning? current, Func<LayoutTuning?, LayoutMetrics> metricsFor,
        Action<LayoutTuning?> preview, Window? near)
    {
        var rows = new[]
        {
            new TuningRow("Icon size", t => t.Icon, (t, v) => t with { Icon = v }, m => m.Icon, 12, 256),
            new TuningRow("Cell width", t => t.CellWidth, (t, v) => t with { CellWidth = v }, m => m.CellWidth, 16, 400, !list),
            new TuningRow("Cell height", t => t.CellHeight, (t, v) => t with { CellHeight = v }, m => m.CellHeight, 16, 400),
            new TuningRow("Horizontal spacing", t => t.GapX, (t, v) => t with { GapX = v }, m => m.GapX, 0, 200, !list),
            new TuningRow("Vertical spacing", t => t.GapY, (t, v) => t with { GapY = v }, m => m.GapY, 0, 200),
            new TuningRow("Edge padding", t => t.Padding, (t, v) => t with { Padding = v }, m => m.Padding, 0, 200),
        };
        var tuning = current ?? new LayoutTuning();
        var boxes = new TextBox[rows.Length];
        var resets = new Button[rows.Length];
        bool updating = false;

        void Refresh(TextBox? skip = null)
        {
            updating = true;
            var m = metricsFor(tuning);
            for (int i = 0; i < rows.Length; i++)
            {
                var own = rows[i].Get(tuning);
                if (boxes[i] != skip) boxes[i].Text = Math.Round(own ?? rows[i].Default(m)).ToString(CultureInfo.CurrentCulture);
                resets[i].Visibility = own is null ? Visibility.Hidden : Visibility.Visible;
            }
            updating = false;
        }
        void Apply(int i, double v, TextBox? skip)
        {
            tuning = rows[i].Set(tuning, Math.Clamp(Math.Round(v), rows[i].Min, rows[i].Max));
            preview(tuning);
            Refresh(skip);
        }
        double Value(int i) => double.TryParse(boxes[i].Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) ? v : rows[i].Min;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        for (int i = 0, r = 0; i < rows.Length; i++)
        {
            int k = i;
            var box = boxes[i] = new TextBox { Style = (Style)Application.Current.Resources["Field"], TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 3, 0, 3) };
            box.ToolTip = "↑/↓ or mouse wheel: 1 px · Shift: 10 px";
            box.TextChanged += (_, _) => { if (!updating && double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v)) Apply(k, v, box); };
            box.LostKeyboardFocus += (_, _) => Refresh();
            box.PreviewKeyDown += (_, e) =>
            {
                int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
                if (e.Key == Key.Up) { Apply(k, Value(k) + step, null); e.Handled = true; }
                else if (e.Key == Key.Down) { Apply(k, Value(k) - step, null); e.Handled = true; }
            };
            box.PreviewMouseWheel += (_, e) =>
            {
                int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
                Apply(k, Value(k) + Math.Sign(e.Delta) * step, null);
                e.Handled = true;
            };
            var reset = resets[i] = new Button
            {
                Content = "↺", ToolTip = "Back to the layout default", Style = (Style)Application.Current.Resources["GhostButton"],
                Width = 24, Height = 24, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Right,
            };
            reset.Click += (_, _) => { tuning = rows[k].Set(tuning, null); preview(tuning); Refresh(); };
            if (!rows[i].Shown) continue;

            grid.RowDefinitions.Add(new RowDefinition());
            var label = new TextBlock { Text = rows[i].Label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
            var px = new TextBlock { Text = "px", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.Resources["FgDim"] };
            foreach (var (el, col) in new (UIElement, int)[] { (label, 0), (box, 1), (px, 2), (reset, 3) })
            {
                Grid.SetRow(el, r);
                Grid.SetColumn(el, col);
                grid.Children.Add(el);
            }
            r++;
        }
        var all = new Button { Content = "Reset all to layout defaults", Style = (Style)Application.Current.Resources["GhostButton"], HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        all.Click += (_, _) => { tuning = new LayoutTuning(); preview(tuning); Refresh(); };
        var panel = new StackPanel();
        panel.Children.Add(grid);
        panel.Children.Add(all);
        Refresh();

        var w = Build("Extended settings",
            $"Exact sizes for this drawer's {layoutName} layout, in pixels. Changes show live. Values you don't change follow the layout.",
            panel, "Done", cancel: true, width: 360);
        if (near is not null)
        {
            // Beside the drawer so the preview stays visible.
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Loaded += (_, _) =>
            {
                var d = PresentationSource.FromVisual(near)?.CompositionTarget.TransformToDevice ?? Matrix.Identity;
                var work = Native.WorkAreaFor(new RECT
                {
                    Left = (int)(near.Left * d.M11), Top = (int)(near.Top * d.M22),
                    Right = (int)((near.Left + near.ActualWidth) * d.M11), Bottom = (int)((near.Top + near.ActualHeight) * d.M22),
                });
                double left = work.Left / d.M11, top = work.Top / d.M22, right = work.Right / d.M11, bottom = work.Bottom / d.M22;
                double x = near.Left + near.ActualWidth + 12;
                if (x + w.ActualWidth > right) x = near.Left - w.ActualWidth - 12;
                w.Left = Math.Clamp(x, left, Math.Max(left, right - w.ActualWidth));
                w.Top = Math.Clamp(near.Top, top, Math.Max(top, bottom - w.ActualHeight));
            };
        }
        return w.ShowDialog() == true;
    }

    static Window Build(string title, string message, UIElement? input, string okText, bool cancel, string cancelText = "Cancel", double width = 380)
    {
        var w = new Window
        {
            Style = (Style)Application.Current.Resources["DialogWindow"],
            Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Title = title, Topmost = true, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };
        Glass.Apply(w);
        var root = new StackPanel { Margin = new Thickness(20, 16, 20, 18) };
        root.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
        root.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = (Brush)Application.Current.Resources["FgDim"], Margin = new Thickness(0, 0, 0, 10) });
        if (input is not null) root.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        if (cancel)
        {
            var c = new Button { Content = cancelText, Style = (Style)Application.Current.Resources["GhostButton"], Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
            buttons.Children.Add(c);
        }
        var ok = new Button { Content = okText, Style = (Style)Application.Current.Resources["PrimaryButton"], IsDefault = true, MinWidth = 72 };
        ok.Click += (_, _) => w.DialogResult = true;
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        w.Content = new Border { Background = new SolidColorBrush(Color.FromArgb(0x99, 0x16, 0x1A, 0x26)), Child = root };
        return w;
    }
}
