using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawers.Core;
using Drawers.Interop;

namespace Drawers.Services;

public sealed record AppEntry(string Name, string ParsingName, string KindLabel);

/// <summary>Installed apps (Win32, Store/MSIX, PWAs) from the shell's AppsFolder.</summary>
public sealed class AppCatalog
{
    readonly ShellWorker _shell;
    Task<IReadOnlyList<AppEntry>>? _cache;

    public AppCatalog(ShellWorker shell) => _shell = shell;

    public Task<IReadOnlyList<AppEntry>> GetAppsAsync(bool refresh = false)
    {
        if (refresh || _cache is null || _cache.IsFaulted) _cache = _shell.Run(Enumerate);
        return _cache;
    }

    static IReadOnlyList<AppEntry> Enumerate()
    {
        var list = new List<AppEntry>();
        var fid = Shell.FOLDERID_AppsFolder;
        var iid = Shell.IID_IShellItem;
        if (Shell.SHGetKnownFolderItem(ref fid, 0, IntPtr.Zero, ref iid, out var folder) != 0) return list;
        var bhid = Shell.BHID_EnumItems;
        var eiid = Shell.IID_IEnumShellItems;
        if (folder.BindToHandler(IntPtr.Zero, ref bhid, ref eiid, out var ppv) != 0) return list;
        var en = (IEnumShellItems)Marshal.GetObjectForIUnknown(ppv);
        Marshal.Release(ppv);
        while (en.Next(1, out var item, out var fetched) == 0 && fetched == 1 && item is not null)
        {
            try
            {
                item.GetDisplayName(SIGDN.NORMALDISPLAY, out var name);
                item.GetDisplayName(SIGDN.PARENTRELATIVEPARSING, out var parsing);
                if (IsNoise(name, parsing)) continue;
                list.Add(new AppEntry(name, parsing, KindOf(parsing)));
            }
            catch (COMException) { }
            finally { Marshal.ReleaseComObject(item); }
        }
        return list.GroupBy(a => a.ParsingName, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                   .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static bool IsNoise(string name, string parsing)
    {
        if (parsing.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return true; // help/web links
        var n = name.ToLowerInvariant();
        return n.StartsWith("uninstall") || n.Contains("readme") || n.EndsWith(" help") || n == "license";
    }

    public static string KindOf(string parsing) =>
        parsing.Contains("_crx_", StringComparison.OrdinalIgnoreCase) ? "Web app"
        : parsing.Contains('!') ? "Store app"
        : "App";
}

/// <summary>Icon extraction (shell image factory) with memory + disk cache, plus a dominant colour per icon.</summary>
public sealed class IconService
{
    public sealed record IconResult(ImageSource Image, Color Dominant);

    readonly ShellWorker _shell;
    readonly ConcurrentDictionary<string, Task<IconResult?>> _memory = new(StringComparer.OrdinalIgnoreCase);
    const int Px = 128;

    public IconService(ShellWorker shell)
    {
        _shell = shell;
        Directory.CreateDirectory(AppPaths.IconCache);
    }

    public static string ShellPathFor(DrawerItem item) => item.Kind == ItemKind.App ? @"shell:AppsFolder\" + item.Target : item.Target;

    public Task<IconResult?> GetAsync(DrawerItem item) => item.Kind == ItemKind.Website
        ? Task.FromResult(LoadCached(CacheFile(item.Target)))
        : GetForShellPath(ShellPathFor(item), item.Kind == ItemKind.File && WantsThumbnail(item.Target));

    /// <summary>Shortcuts and programs show their icon; only real documents/images get a thumbnail.</summary>
    static bool WantsThumbnail(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is not (".lnk" or ".url" or ".exe" or ".appref-ms" or ".bat" or ".cmd" or ".msc" or ".ico");

    public Task<IconResult?> GetForShellPath(string path, bool allowThumbnail)
    {
        var key = path + "|" + allowThumbnail;
        var task = _memory.GetOrAdd(key, _ => LoadAsync(path, allowThumbnail));
        // Never remember a failure: the next request tries again.
        _ = task.ContinueWith(t => { if (t.IsFaulted || t.Result is null) _memory.TryRemove(new KeyValuePair<string, Task<IconResult?>>(key, task)); }, TaskScheduler.Default);
        return task;
    }

    static readonly int[] RetryDelaysMs = { 0, 1000, 3000, 10000 };

    async Task<IconResult?> LoadAsync(string path, bool allowThumbnail)
    {
        // Bumped whenever extraction improves, so old (e.g. small framed) icons are extracted again.
        var file = CacheFile("r4|" + path);
        // Thumbnails can change, so files are extracted fresh; apps/shortcuts/folders come from the disk cache.
        if (!allowThumbnail && LoadCached(file) is { } cached) return cached;
        // Extraction fails now and then (shell busy at sign-in, target briefly missing during an update): retry.
        foreach (var delay in RetryDelaysMs)
        {
            if (delay > 0) await Task.Delay(delay);
            var raw = await _shell.Run(() => Extract(path, allowThumbnail));
            if (raw is null) continue;
            var bmp = BitmapSource.Create(raw.Value.Width, raw.Value.Height, 96, 96, PixelFormats.Pbgra32, null, raw.Value.Pixels, raw.Value.Width * 4);
            bmp.Freeze();
            SavePng(bmp, file);
            return new IconResult(bmp, Dominant(raw.Value.Pixels));
        }
        // Last icon that worked beats a letter tile.
        if (LoadCached(file) is { } lastGood) return lastGood;
        Log.Info("No icon for " + path);
        return null;
    }

    static (byte[] Pixels, int Width, int Height)? Extract(string path, bool allowThumbnail)
    {
        if (UrlShortcutIcon(path) is { } fromUrl) return TrimPadding(fromUrl);
        // Launcher games in the app list (steam://rungameid/…, com.epicgames.launcher://…) are .url shortcuts in
        // the Start menu underneath: same small framed rendering, same fix.
        if (path.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase) && path.Contains("://")
            && StartMenuUrl(path[17..]) is { } shortcut && UrlShortcutIcon(shortcut) is { } fromApp)
            return TrimPadding(fromApp);
        var iid = typeof(IShellItemImageFactory).GUID;
        if (Shell.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item) != 0) return null;
        try
        {
            var factory = (IShellItemImageFactory)item;
            var flags = allowThumbnail ? SIIGBF.RESIZETOFIT : SIIGBF.ICONONLY;
            if (factory.GetImage(new SIZE { cx = Px, cy = Px }, flags, out var hbm) != 0) return null;
            try
            {
                var raw = Shell.ReadBitmap(hbm);
                return raw is { } r && !allowThumbnail ? TrimPadding(r) : raw;
            }
            finally { Shell.DeleteObject(hbm); }
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    static Dictionary<string, string>? _startMenuUrls;
    static DateTime _startMenuScanned;

    /// <summary>The Start menu .url shortcut whose URL= is <paramref name="url"/> (rescanned at most once a minute on a miss).</summary>
    static string? StartMenuUrl(string url)
    {
        if (_startMenuUrls is { } index && index.TryGetValue(url, out var hit)) return hit;
        if (_startMenuUrls is not null && DateTime.UtcNow - _startMenuScanned < TimeSpan.FromMinutes(1)) return null;
        var fresh = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            try
            {
                var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                foreach (var file in Directory.EnumerateFiles(Environment.GetFolderPath(root), "*.url", opts))
                    foreach (var line in File.ReadLines(file))
                        if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) { fresh.TryAdd(line[4..].Trim(), file); break; }
            }
            catch (Exception ex) { Log.Error("Scanning Start menu shortcuts", ex); }
        }
        _startMenuUrls = fresh;
        _startMenuScanned = DateTime.UtcNow;
        return fresh.GetValueOrDefault(url);
    }

    /// <summary>
    /// .url shortcuts (Steam, Epic, …) name their icon file, but the shell's handler for them only renders a small
    /// framed copy. Read the named .ico/.exe directly at full size instead.
    /// </summary>
    static (byte[] Pixels, int Width, int Height)? UrlShortcutIcon(string path)
    {
        if (!path.EndsWith(".url", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return null;
        string? iconFile = null;
        int index = 0;
        foreach (var line in File.ReadLines(path))
        {
            if (line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase)) iconFile = Environment.ExpandEnvironmentVariables(line[9..].Trim().Trim('"'));
            else if (line.StartsWith("IconIndex=", StringComparison.OrdinalIgnoreCase)) int.TryParse(line[10..].Trim(), out index);
        }
        if (string.IsNullOrEmpty(iconFile) || !File.Exists(iconFile)) return null;

        var icons = new IntPtr[1];
        if (Shell.PrivateExtractIcons(iconFile, index, Px, Px, icons, new uint[1], 1, 0) is 0 or uint.MaxValue || icons[0] == IntPtr.Zero) return null;
        try
        {
            var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icons[0], System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var conv = new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
            var px = new byte[conv.PixelWidth * conv.PixelHeight * 4];
            conv.CopyPixels(px, conv.PixelWidth * 4, 0);
            return (px, conv.PixelWidth, conv.PixelHeight);
        }
        catch (Exception ex) { Log.Error("Icon file " + iconFile, ex); return null; }
        finally { Shell.DestroyIcon(icons[0]); }
    }

    /// <summary>
    /// Apps that only ship small icons come back as a 32 px glyph centred in a transparent 128 px canvas.
    /// Crop to the visible square so every icon fills its tile.
    /// </summary>
    static (byte[] Pixels, int Width, int Height) TrimPadding((byte[] Pixels, int Width, int Height) raw)
    {
        var (px, w, h) = raw;
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            if (px[(y * w + x) * 4 + 3] > 8)
            {
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
            }
        if (maxX < 0) return raw;
        int side = Math.Max(maxX - minX, maxY - minY) + 1;
        if (side > w * 0.7) return raw; // already fills the canvas
        int cx = (minX + maxX + 1) / 2, cy = (minY + maxY + 1) / 2;
        int x0 = Math.Clamp(cx - side / 2, 0, w - side), y0 = Math.Clamp(cy - side / 2, 0, h - side);
        var outPx = new byte[side * side * 4];
        for (int y = 0; y < side; y++)
            Buffer.BlockCopy(px, ((y0 + y) * w + x0) * 4, outPx, y * side * 4, side * 4);
        return (outPx, side, side);
    }

    /// <summary>Saves an icon (e.g. a favicon) under the cache key of <paramref name="key"/>.</summary>
    public IconResult? Store(string key, BitmapSource bmp)
    {
        var file = CacheFile(key);
        SavePng(bmp, file);
        return LoadCached(file);
    }

    public static IconResult? LoadCached(string file)
    {
        if (!File.Exists(file)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(file);
            bmp.EndInit();
            bmp.Freeze();
            var conv = new FormatConvertedBitmap(bmp, PixelFormats.Pbgra32, null, 0);
            var px = new byte[conv.PixelWidth * conv.PixelHeight * 4];
            conv.CopyPixels(px, conv.PixelWidth * 4, 0);
            return new IconResult(bmp, Dominant(px));
        }
        catch (Exception ex) { Log.Error("Icon cache read " + file, ex); return null; }
    }

    static void SavePng(BitmapSource bmp, string file)
    {
        try
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(file);
            enc.Save(fs);
        }
        catch (Exception ex) { Log.Error("Icon cache write", ex); }
    }

    public static string CacheFile(string key)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes("v2|" + key.ToLowerInvariant())));
        return Path.Combine(AppPaths.IconCache, hash[..20] + ".png");
    }

    /// <summary>Saturation-weighted average colour of opaque pixels; used for icon backplates.</summary>
    static Color Dominant(byte[] px)
    {
        double r = 0, g = 0, b = 0, wsum = 0;
        for (int i = 0; i + 3 < px.Length; i += 16)
        {
            int a = px[i + 3];
            if (a < 200) continue;
            int bb = px[i], gg = px[i + 1], rr = px[i + 2];
            int max = Math.Max(rr, Math.Max(gg, bb)), min = Math.Min(rr, Math.Min(gg, bb));
            double w = 0.15 + (max - min) / 255.0;
            r += rr * w; g += gg * w; b += bb * w; wsum += w;
        }
        if (wsum == 0) return Color.FromRgb(80, 90, 110);
        var c = Color.FromRgb((byte)(r / wsum), (byte)(g / wsum), (byte)(b / wsum));
        // Darken very light colours so white glyphs/icons stay readable on the plate.
        double lum = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;
        if (lum > 0.65) c = Color.FromRgb((byte)(c.R * 0.65), (byte)(c.G * 0.65), (byte)(c.B * 0.65));
        return c;
    }
}

public static class Launcher
{
    public static void Open(DrawerItem item, bool asAdmin = false)
    {
        // AppsFolder entries can be URLs (steam://…); those launch directly.
        bool viaAppsFolder = item.Kind == ItemKind.App && !item.Target.Contains("://", StringComparison.Ordinal);
        var psi = new ProcessStartInfo(viaAppsFolder ? @"shell:AppsFolder\" + item.Target : item.Target)
        {
            UseShellExecute = true,
        };
        if (asAdmin) psi.Verb = "runas";
        if (item.Kind is ItemKind.File or ItemKind.Folder && File.Exists(item.Target))
            psi.WorkingDirectory = Path.GetDirectoryName(item.Target) ?? "";
        try
        {
            Process.Start(psi);
            item.LaunchCount++;
            item.LastLaunched = DateTime.Now;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { /* UAC cancelled */ }
    }

    public static bool CanRunAsAdmin(DrawerItem item) =>
        item.Kind == ItemKind.App && !item.Target.Contains('!')
        || item.Kind == ItemKind.File && Path.GetExtension(item.Target).ToLowerInvariant() is ".exe" or ".lnk" or ".bat" or ".cmd" or ".msi";

    public static string? LocationOf(DrawerItem item) => item.Kind switch
    {
        ItemKind.File or ItemKind.Folder => item.Target,
        ItemKind.App when Path.IsPathRooted(item.Target) && File.Exists(item.Target) => item.Target,
        _ => null,
    };

    public static void ShowInExplorer(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });

    public static void OpenFolder(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
}
