using System.Net.Http;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawers.Core;
using Drawers.Interop;

namespace Drawers.Services;

/// <summary>Fences-style handling of Desktop files: move into %USERPROFILE%\Drawers\&lt;drawer&gt; and back.</summary>
public static class DesktopFiles
{
    public static bool IsOnUserDesktop(string path)
    {
        var dir = Path.GetDirectoryName(path);
        return dir is not null && FileNaming.SameDirectory(dir, AppPaths.UserDesktop);
    }

    public static string StorageDir(Drawer drawer)
    {
        drawer.StorageFolder ??= FileNaming.UniquePath(AppPaths.Storage, FileNaming.SanitizeFolderName(drawer.Title), Directory.Exists)
            .Split(Path.DirectorySeparatorChar).Last();
        var dir = Path.Combine(AppPaths.Storage, drawer.StorageFolder);
        Directory.CreateDirectory(dir);
        return dir;
    }

    static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

    static void MovePath(string from, string to)
    {
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
    }

    /// <summary>Builds an item for a dropped path. Desktop files are moved; anything else is linked.</summary>
    public static DrawerItem CreateItem(string path, Drawer drawer)
    {
        bool isDir = Directory.Exists(path);
        var item = new DrawerItem
        {
            Kind = isDir ? ItemKind.Folder : ItemKind.File,
            Name = DisplayName(path),
            Target = path,
        };
        if (IsOnUserDesktop(path))
        {
            try
            {
                var dest = FileNaming.UniquePath(StorageDir(drawer), Path.GetFileName(path), Exists);
                MovePath(path, dest);
                item.Target = dest;
                item.OriginalPath = path;
            }
            catch (Exception ex) { Log.Error($"Move {path} into drawer failed, linking instead", ex); }
        }
        else if (IsOnSharedDesktop(path) && File.Exists(path))
        {
            // Only admins may delete from the shared (Public) Desktop: copy it in now, remove the original
            // through one elevated helper run per batch (see FlushShared).
            try
            {
                var dest = FileNaming.UniquePath(StorageDir(drawer), Path.GetFileName(path), Exists);
                File.Copy(path, dest);
                item.Target = dest;
                item.OriginalPath = path;
                PendingShared.Add((item, path, dest));
                if (PendingShared.Count == 1) Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => _ = FlushShared()));
            }
            catch (Exception ex) { Log.Error($"Copy {path} into drawer failed, linking instead", ex); }
        }
        return item;
    }

    public static string SharedDesktop => Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

    public static bool IsOnSharedDesktop(string path)
    {
        var dir = Path.GetDirectoryName(path);
        return dir is not null && SharedDesktop.Length > 0 && FileNaming.SameDirectory(dir, SharedDesktop);
    }

    static readonly List<(DrawerItem Item, string Original, string Copy)> PendingShared = new();

    /// <summary>
    /// Removes this batch's originals from the shared Desktop. Once the user has allowed it, that is a plain delete;
    /// the first time it takes one UAC prompt (Drawers.exe --remove-shared), which also lets this user change the
    /// shared Desktop from then on so it never asks again.
    /// Declined or failed: the copies are dropped again and those items simply link to the shared shortcut.
    /// </summary>
    static async Task FlushShared()
    {
        var batch = PendingShared.ToList();
        PendingShared.Clear();
        if (batch.Count == 0) return;
        int code = 0;
        var locked = new List<string>();
        foreach (var (_, original, _) in batch)
        {
            try { File.Delete(original); }
            catch (UnauthorizedAccessException) { locked.Add(original); }
            catch (Exception ex) { Log.Error("Remove shared " + original, ex); }
        }
        if (locked.Count > 0)
        {
            code = -1;
            try
            {
                var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
                var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
                {
                    Arguments = $"--remove-shared --grant {sid} " + string.Join(" ", locked.Select(p => $"\"{p}\"")),
                    UseShellExecute = true,
                    Verb = "runas",
                };
                using var p = System.Diagnostics.Process.Start(psi);
                if (p is not null) { await p.WaitForExitAsync(); code = p.ExitCode; }
            }
            catch (System.ComponentModel.Win32Exception ex) { Log.Info("Shared Desktop removal declined: " + ex.Message); }
            catch (Exception ex) { Log.Error("Shared Desktop removal", ex); }
        }
        foreach (var (_, original, _) in batch)
            if (!File.Exists(original)) Shell.NotifyGone(original);

        bool changed = false;
        foreach (var (item, original, copy) in batch)
        {
            if (!File.Exists(original)) continue; // removed: the item keeps its copy, "Remove" puts it back on the Desktop
            try { if (string.Equals(item.Target, copy, StringComparison.OrdinalIgnoreCase)) File.Delete(copy); }
            catch (Exception ex) { Log.Error("Dropping copy " + copy, ex); }
            item.Target = original;
            item.OriginalPath = null;
            changed = true;
        }
        if (changed || code == 0) App.Current.Config.Changed();
    }

    /// <summary>
    /// Elevated helper: deletes the given files, but only ones lying directly on the shared Desktop.
    /// "--grant &lt;sid&gt;" first gives that user Modify on the shared Desktop (files included), so later moves need no prompt.
    /// </summary>
    public static int RemoveShared(IEnumerable<string> args)
    {
        var paths = args.ToList();
        if (paths.Count >= 2 && paths[0] == "--grant")
        {
            GrantSharedDesktop(paths[1]);
            paths = paths.Skip(2).ToList();
        }
        int failed = 0;
        foreach (var p in paths)
        {
            try
            {
                if (IsOnSharedDesktop(p) && File.Exists(p)) File.Delete(p);
                else failed++;
            }
            catch (Exception ex) { failed++; Log.Error("Remove shared " + p, ex); }
        }
        return failed;
    }

    static void GrantSharedDesktop(string sid)
    {
        try
        {
            var dir = new DirectoryInfo(SharedDesktop);
            var acl = dir.GetAccessControl();
            acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                new System.Security.Principal.SecurityIdentifier(sid),
                System.Security.AccessControl.FileSystemRights.Modify,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None,
                System.Security.AccessControl.AccessControlType.Allow));
            dir.SetAccessControl(acl);
            Log.Info($"Shared Desktop: {sid} may now change it without a prompt");
        }
        catch (Exception ex) { Log.Error("Granting shared Desktop access", ex); }
    }

    public static string DisplayName(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\'));
        if (string.IsNullOrEmpty(name)) return path; // drive root
        var ext = Path.GetExtension(name).ToLowerInvariant();
        return ext is ".lnk" or ".url" or ".appref-ms" ? Path.GetFileNameWithoutExtension(name) : name;
    }

    /// <summary>Puts a moved file back on the Desktop (under its original name when free).</summary>
    public static void Restore(DrawerItem item)
    {
        if (item.OriginalPath is null || !Exists(item.Target)) return;
        var dest = FileNaming.UniquePath(AppPaths.UserDesktop, Path.GetFileName(item.OriginalPath), Exists);
        MovePath(item.Target, dest);
        item.Target = dest;
        item.OriginalPath = null;
    }

    /// <summary>Moves an item's stored file from one drawer's folder to another's.</summary>
    public static void Transfer(DrawerItem item, Drawer to)
    {
        if (item.OriginalPath is null || !Exists(item.Target)) return;
        var dest = FileNaming.UniquePath(StorageDir(to), Path.GetFileName(item.Target), Exists);
        MovePath(item.Target, dest);
        item.Target = dest;
    }

    /// <summary>Renames the drawer's storage folder to match a new title.</summary>
    public static void RenameStorage(Drawer drawer)
    {
        if (drawer.StorageFolder is null) return;
        var oldDir = Path.Combine(AppPaths.Storage, drawer.StorageFolder);
        var wanted = FileNaming.SanitizeFolderName(drawer.Title);
        if (string.Equals(wanted, drawer.StorageFolder, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(oldDir)) return;
        var newDir = FileNaming.UniquePath(AppPaths.Storage, wanted, Directory.Exists);
        try
        {
            Directory.Move(oldDir, newDir);
            drawer.StorageFolder = Path.GetFileName(newDir);
            foreach (var it in drawer.Items.Where(i => i.OriginalPath is not null && i.Target.StartsWith(oldDir + "\\", StringComparison.OrdinalIgnoreCase)))
                it.Target = newDir + it.Target[oldDir.Length..];
        }
        catch (Exception ex) { Log.Error("Rename storage folder", ex); }
    }

    public static void RemoveStorageIfEmpty(Drawer drawer)
    {
        if (drawer.StorageFolder is null) return;
        var dir = Path.Combine(AppPaths.Storage, drawer.StorageFolder);
        try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
        catch (Exception ex) { Log.Error("Remove storage folder", ex); }
    }
}

/// <summary>Fetches a site's title and best raster icon (no third-party favicon service).</summary>
public sealed class FaviconService
{
    static readonly HttpClient Http = CreateClient();
    readonly IconService _icons;

    public FaviconService(IconService icons) => _icons = icons;

    static HttpClient CreateClient()
    {
        var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromSeconds(8) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Drawers/0.1");
        return c;
    }

    public async Task<(string? Title, IconService.IconResult? Icon)> FetchAsync(Uri url)
    {
        string? title = null;
        IReadOnlyList<Uri> candidates = new[] { new Uri(url, "/favicon.ico") };
        try
        {
            var resp = await Http.GetAsync(url);
            var page = resp.RequestMessage?.RequestUri ?? url;
            var html = await resp.Content.ReadAsStringAsync();
            if (html.Length > 400_000) html = html[..400_000];
            title = UrlHelper.Title(html);
            candidates = UrlHelper.IconCandidates(html, page);
        }
        catch (Exception ex) { Log.Info($"Favicon page fetch {url}: {ex.Message}"); }

        foreach (var c in candidates.Take(5))
        {
            try
            {
                var bytes = await Http.GetByteArrayAsync(c);
                var bmp = Decode(bytes);
                if (bmp is null || bmp.PixelWidth < 16) continue;
                return (title, _icons.Store(url.ToString(), bmp));
            }
            catch (Exception ex) { Log.Info($"Favicon {c}: {ex.Message}"); }
        }
        return (title, null);
    }

    static BitmapSource? Decode(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).First(); // .ico has several sizes
        frame.Freeze();
        return frame;
    }
}

/// <summary>Watches rule source folders and files new matches into drawers.</summary>
public sealed class RulesEngine : IDisposable
{
    readonly ConfigService _config;
    readonly Dispatcher _ui;
    readonly List<FileSystemWatcher> _watchers = new();
    readonly Dictionary<string, DispatcherTimer> _pending = new(StringComparer.OrdinalIgnoreCase);
    // Files the user took out of a drawer: never re-file them automatically.
    readonly HashSet<string> _ignored = new(StringComparer.OrdinalIgnoreCase);

    public void Ignore(string path) => _ignored.Add(path);

    /// <summary>Raised (on the UI thread) to add an item to a drawer.</summary>
    public event Action<Drawer, DrawerItem>? ItemFiled;

    public RulesEngine(ConfigService config, Dispatcher ui)
    {
        _config = config;
        _ui = ui;
    }

    public static string Resolve(string folder) => folder switch
    {
        "Desktop" => AppPaths.UserDesktop,
        "Downloads" => Shell.DownloadsPath(),
        _ => Environment.ExpandEnvironmentVariables(folder),
    };

    public void Restart()
    {
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
        foreach (var dir in _config.Config.Rules.Where(r => r.Enabled).Select(r => Resolve(r.SourceFolder)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                var w = new FileSystemWatcher(dir) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
                w.Created += (_, e) => Queue(e.FullPath);
                w.Renamed += (_, e) => Queue(e.FullPath);
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch (Exception ex) { Log.Error("Watch " + dir, ex); }
        }
    }

    void Queue(string path) => _ui.BeginInvoke(() =>
    {
        // Debounce: downloads and copies fire several events; act once the file has settled.
        if (_pending.TryGetValue(path, out var t)) t.Stop();
        t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        t.Tick += (_, _) => { t.Stop(); _pending.Remove(path); TryFile(path, attempt: 0); };
        _pending[path] = t;
        t.Start();
    });

    void TryFile(string path, int attempt)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return;
        if (File.Exists(path) && IsLocked(path))
        {
            if (attempt < 10) _ui.InvokeAsync(async () => { await Task.Delay(3000); TryFile(path, attempt + 1); });
            return;
        }
        Apply(path);
    }

    /// <summary>Runs every enabled rule against one path. Returns true when it was filed.</summary>
    public bool Apply(string path)
    {
        var name = Path.GetFileName(path);
        if (FileNaming.IsTempOrSystem(name) || _ignored.Contains(path)) return false;
        try { if ((File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0) return false; }
        catch { return false; }
        var dir = Path.GetDirectoryName(path)!;
        foreach (var rule in _config.Config.Rules.Where(r => r.Enabled))
        {
            if (!FileNaming.SameDirectory(Resolve(rule.SourceFolder), dir) || !Glob.IsMatch(name, rule.Patterns)) continue;
            var drawer = _config.Config.Drawers.FirstOrDefault(d => d.Id == rule.TargetDrawerId);
            if (drawer is null) continue;
            if (drawer.Items.Any(i => string.Equals(i.Target, path, StringComparison.OrdinalIgnoreCase))) return false;
            ItemFiled?.Invoke(drawer, DesktopFiles.CreateItem(path, drawer));
            return true;
        }
        return false;
    }

    /// <summary>Applies rules to everything already sitting in the source folders.</summary>
    public int ApplyNow()
    {
        int n = 0;
        foreach (var dir in _config.Config.Rules.Where(r => r.Enabled).Select(r => Resolve(r.SourceFolder)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var p in Directory.EnumerateFileSystemEntries(dir).ToList())
                if (Apply(p)) n++;
        }
        return n;
    }

    static bool IsLocked(string path)
    {
        try { using var _ = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None); return false; }
        catch (IOException) { return true; }
        catch { return false; }
    }

    public void Dispose()
    {
        foreach (var w in _watchers) w.Dispose();
    }
}
