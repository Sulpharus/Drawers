using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Drawers.Interop;

namespace Drawers.Services;

[ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDesktopWallpaper
{
    void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint index);
    uint GetMonitorDevicePathCount();
    RECT GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId);
    void SetBackgroundColor(uint color);
    uint GetBackgroundColor();
    void SetPosition(int position);
    int GetPosition();
}

[ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
class DesktopWallpaperClass { }

/// <summary>
/// Renders the current wallpaper across the virtual screen, blurred, at reduced scale.
/// Drawers paint the slice behind them, which gives a glass look that works for
/// windows attached to the desktop (DWM backdrops do not).
/// </summary>
public sealed class WallpaperService
{
    public const double Scale = 0.25;
    const double BlurRadius = 18; // at 1/4 scale ≈ 72 px

    public BitmapSource? Blurred { get; private set; }
    /// <summary>Virtual-screen origin in physical pixels.</summary>
    public RECT Virtual { get; private set; }

    public event EventHandler? Changed;

    public void Refresh()
    {
        try
        {
            Virtual = Native.VirtualScreen();
            Blurred = Render();
        }
        catch (Exception ex)
        {
            Log.Error("Wallpaper render", ex);
            Blurred = null;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    BitmapSource Render()
    {
        var v = Virtual;
        int w = Math.Max(1, (int)(v.Width * Scale)), h = Math.Max(1, (int)(v.Height * Scale));
        var sharp = new DrawingVisual();
        using (var dc = sharp.RenderOpen())
        {
            var dw = (IDesktopWallpaper)new DesktopWallpaperClass();
            try
            {
                uint bg = dw.GetBackgroundColor(); // COLORREF 0x00BBGGRR
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb((byte)bg, (byte)(bg >> 8), (byte)(bg >> 16))), null, new Rect(0, 0, w, h));
                int position = dw.GetPosition();
                if (position == 5 /* Span */)
                {
                    var img = Load(dw.GetWallpaper(null));
                    if (img is not null) DrawPositioned(dc, img, new Rect(0, 0, w, h), 4 /* Fill */);
                }
                else
                {
                    uint n = dw.GetMonitorDevicePathCount();
                    for (uint i = 0; i < n; i++)
                    {
                        string id;
                        RECT r;
                        try { id = dw.GetMonitorDevicePathAt(i); r = dw.GetMonitorRECT(id); }
                        catch (COMException) { continue; } // inactive monitor
                        var img = Load(dw.GetWallpaper(id)) ?? Load(TranscodedFallback());
                        if (img is null) continue;
                        var dest = new Rect((r.Left - v.Left) * Scale, (r.Top - v.Top) * Scale, r.Width * Scale, r.Height * Scale);
                        DrawPositioned(dc, img, dest, position);
                    }
                }
            }
            finally { Marshal.ReleaseComObject(dw); }
        }
        var sharpBmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        sharpBmp.Render(sharp);

        // Blur with an over-scanned copy underneath so edges don't fade to transparent.
        int pad = (int)(BlurRadius * 2);
        var blur = new DrawingVisual { Effect = new BlurEffect { Radius = BlurRadius, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality } };
        using (var dc = blur.RenderOpen())
        {
            dc.DrawImage(sharpBmp, new Rect(0, 0, w + 2 * pad, h + 2 * pad));
            dc.DrawImage(sharpBmp, new Rect(pad, pad, w, h));
        }
        var blurred = new RenderTargetBitmap(w + 2 * pad, h + 2 * pad, 96, 96, PixelFormats.Pbgra32);
        blurred.Render(blur);
        var cropped = new CroppedBitmap(blurred, new Int32Rect(pad, pad, w, h));
        var final = new WriteableBitmap(cropped);
        final.Freeze();
        return final;
    }

    sealed record WallImage(BitmapSource Img, int PixelWidth, int PixelHeight);

    static void DrawPositioned(DrawingContext dc, WallImage wall, Rect dest, int position)
    {
        var img = wall.Img;
        double iw = wall.PixelWidth * Scale, ih = wall.PixelHeight * Scale;
        dc.PushClip(new RectangleGeometry(dest));
        switch (position)
        {
            case 0: // Center
                dc.DrawImage(img, new Rect(dest.X + (dest.Width - iw) / 2, dest.Y + (dest.Height - ih) / 2, iw, ih));
                break;
            case 1: // Tile
                for (double y = dest.Y; y < dest.Bottom; y += ih)
                for (double x = dest.X; x < dest.Right; x += iw)
                    dc.DrawImage(img, new Rect(x, y, iw, ih));
                break;
            case 2: // Stretch
                dc.DrawImage(img, dest);
                break;
            default: // 3 Fit, 4 Fill
            {
                double s = position == 3
                    ? Math.Min(dest.Width / wall.PixelWidth, dest.Height / wall.PixelHeight)
                    : Math.Max(dest.Width / wall.PixelWidth, dest.Height / wall.PixelHeight);
                double dw = wall.PixelWidth * s, dh = wall.PixelHeight * s;
                dc.DrawImage(img, new Rect(dest.X + (dest.Width - dw) / 2, dest.Y + (dest.Height - dh) / 2, dw, dh));
                break;
            }
        }
        dc.Pop();
    }

    static string TranscodedFallback() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");

    static WallImage? Load(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            var frame = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            int ow = frame.PixelWidth, oh = frame.PixelHeight;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 1280; // plenty for a blurred 1/4-scale backdrop
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return new WallImage(bmp, ow, oh); // original size drives Center/Tile maths
        }
        catch (Exception ex) { Log.Error("Wallpaper load " + path, ex); return null; }
    }
}
