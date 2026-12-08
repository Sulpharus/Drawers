using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Drawers.Core;

namespace Drawers;

/// <summary>Draws an item icon on an optional shaped backplate (Smart-Launcher style).</summary>
public sealed class IconView : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = Dp<ImageSource?>(nameof(Source), null);
    public static readonly DependencyProperty PlateProperty = Dp(nameof(Plate), Color.FromRgb(70, 80, 100));
    public static readonly DependencyProperty ShapeProperty = Dp(nameof(Shape), IconShape.Original);
    public static readonly DependencyProperty GlyphProperty = Dp(nameof(Glyph), "?");

    public ImageSource? Source { get => (ImageSource?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public Color Plate { get => (Color)GetValue(PlateProperty); set => SetValue(PlateProperty, value); }
    public IconShape Shape { get => (IconShape)GetValue(ShapeProperty); set => SetValue(ShapeProperty, value); }
    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

    static DependencyProperty Dp<T>(string name, T def) =>
        DependencyProperty.Register(name, typeof(T), typeof(IconView), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));

    static readonly Pen Rim = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), 1));

    protected override void OnRender(DrawingContext dc)
    {
        double s = Math.Min(ActualWidth, ActualHeight);
        if (s <= 0) return;
        var shape = Shape;
        var box = new Rect((ActualWidth - s) / 2, (ActualHeight - s) / 2, s, s);
        if (shape == IconShape.Hexagon)
        {
            // Hex bounds are taller than wide (h = w / 0.866): use the full cell height when it allows.
            double hw = Math.Min(ActualWidth, ActualHeight * 0.866), hh = hw / 0.866;
            box = new Rect((ActualWidth - hw) / 2, (ActualHeight - hh) / 2, hw, hh);
            s = hw;
        }
        var hasImage = Source is not null;

        if (shape == IconShape.Original)
        {
            if (hasImage) { DrawImage(dc, box); return; }
            shape = IconShape.Squircle; // letter tile fallback
        }

        Geometry g = shape switch
        {
            IconShape.Circle => new EllipseGeometry(box),
            IconShape.Hexagon => Hexagon(box),
            _ => new RectangleGeometry(box, s * 0.28, s * 0.28),
        };
        var top = Plate;
        var plate = new LinearGradientBrush(Lighten(top, 0.18), Darken(top, 0.12), 90);
        plate.Freeze();
        dc.DrawGeometry(plate, Rim, g);

        if (hasImage)
        {
            double inset = shape == IconShape.Hexagon ? 0.22 : 0.19, side = s * (1 - 2 * inset);
            DrawImage(dc, new Rect(box.X + (box.Width - side) / 2, box.Y + (box.Height - side) / 2, side, side));
        }
        else
        {
            var ft = new FormattedText(Glyph, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                s * 0.42, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(ft, new Point(box.X + (box.Width - ft.Width) / 2, box.Y + (box.Height - ft.Height) / 2));
        }
    }

    void DrawImage(DrawingContext dc, Rect r)
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        dc.DrawImage(Source, r);
    }

    public static Geometry Hexagon(Rect b)
    {
        // Pointy-top hexagon filling b.
        double w = b.Width, x = b.X;
        var pts = new[]
        {
            new Point(x + w / 2, b.Top), new Point(x + w, b.Top + b.Height * 0.25), new Point(x + w, b.Top + b.Height * 0.75),
            new Point(x + w / 2, b.Bottom), new Point(x, b.Top + b.Height * 0.75), new Point(x, b.Top + b.Height * 0.25),
        };
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(pts[0], true, true);
            ctx.PolyLineTo(pts[1..], true, true);
        }
        geo.Freeze();
        return geo;
    }

    static Color Lighten(Color c, double f) => Color.FromRgb((byte)(c.R + (255 - c.R) * f), (byte)(c.G + (255 - c.G) * f), (byte)(c.B + (255 - c.B) * f));
    static Color Darken(Color c, double f) => Color.FromRgb((byte)(c.R * (1 - f)), (byte)(c.G * (1 - f)), (byte)(c.B * (1 - f)));
    static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
}

/// <summary>Arranges drawer items using <see cref="LayoutEngine"/>.</summary>
public sealed class DrawerItemsPanel : Panel
{
    public static readonly DependencyProperty LayoutProperty = DependencyProperty.Register(nameof(Layout), typeof(DrawerLayout), typeof(DrawerItemsPanel),
        new FrameworkPropertyMetadata(DrawerLayout.Grid, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty MetricsProperty = DependencyProperty.Register(nameof(Metrics), typeof(LayoutMetrics), typeof(DrawerItemsPanel),
        new FrameworkPropertyMetadata(LayoutMetrics.For(DrawerLayout.Grid, IconSize.Medium, true), FrameworkPropertyMetadataOptions.AffectsMeasure));

    public DrawerLayout Layout { get => (DrawerLayout)GetValue(LayoutProperty); set => SetValue(LayoutProperty, value); }
    public static readonly DependencyProperty AlignProperty = DependencyProperty.Register(nameof(Align), typeof(ItemAlignment), typeof(DrawerItemsPanel),
        new FrameworkPropertyMetadata(ItemAlignment.Center, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public LayoutMetrics Metrics { get => (LayoutMetrics)GetValue(MetricsProperty); set => SetValue(MetricsProperty, value); }
    public ItemAlignment Align { get => (ItemAlignment)GetValue(AlignProperty); set => SetValue(AlignProperty, value); }

    public IReadOnlyList<Slot> Slots { get; private set; } = Array.Empty<Slot>();

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 320 : available.Width;
        var (slots, height) = LayoutEngine.Arrange(Layout, InternalChildren.Count, width, Metrics, Align);
        Slots = slots;
        for (int i = 0; i < InternalChildren.Count; i++)
            InternalChildren[i].Measure(new Size(slots[i].Width, slots[i].Height));
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        for (int i = 0; i < InternalChildren.Count && i < Slots.Count; i++)
        {
            var s = Slots[i];
            InternalChildren[i].Arrange(new Rect(s.X, s.Y, s.Width, s.Height));
        }
        return final;
    }

    public int InsertIndexAt(Point p) => LayoutEngine.InsertIndexAt(Slots, p.X, p.Y, Layout);
}
