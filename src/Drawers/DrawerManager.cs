using System.Text;
using System.Windows;
using System.Windows.Threading;
using Drawers.Core;
using Drawers.Interop;
using Drawers.Services;
using Drawers.Views;

namespace Drawers;

/// <summary>Creates, tracks and coordinates drawer windows and their items.</summary>
public sealed partial class DrawerManager
{
    readonly App _app;
    readonly List<DrawerWindow> _windows = new();
    PickerWindow? _picker;
    RulesWindow? _rules;

    public DrawerManager(App app) => _app = app;

    public IReadOnlyList<DrawerViewModel> Drawers => _windows.Select(w => w.Vm).ToList();
    DrawersConfig Config => _app.Config.Config;

    public void ShowAll()
    {
        // Drop stack entries for drawers that no longer exist (hand-edited config, old bugs).
        foreach (var g in Config.Groups.ToList())
        {
            g.Members.RemoveAll(id => Config.Drawers.All(d => d.Id != id));
            if (g.Members.Count < 2) Config.Groups.Remove(g);
        }
        // Stacked drawers can't be transparent (older versions allowed it).
        foreach (var d in Config.Drawers.Where(d => d.Transparent && GroupOf(d) is not null)) d.Transparent = false;
        RelinkMissingFiles();
        RemoveDuplicates();
        foreach (var d in Config.Drawers) Show(d);
        LayoutAll();
    }

    /// <summary>
    /// Launchers (Steam, Riot, GOG…) delete and recreate their Desktop shortcuts on updates, and files move between
    /// drawer folders. Point items whose file is gone at a file of the same name in the drawer folders, on the
    /// Desktop or in the Start menu.
    /// </summary>
    void RelinkMissingFiles()
    {
        var missing = Config.Drawers.SelectMany(d => d.Items)
            .Where(i => i.Kind == ItemKind.File && !File.Exists(i.Target)).ToList();
        if (missing.Count == 0) return;

        var roots = new[]
        {
            (AppPaths.Storage, true), (AppPaths.UserDesktop, false),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), false),
            (Environment.GetFolderPath(Environment.SpecialFolder.Programs), true),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), true),
        };
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, deep) in roots)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                var opts = new EnumerationOptions { RecurseSubdirectories = deep, IgnoreInaccessible = true };
                foreach (var f in Directory.EnumerateFiles(root, "*", opts)) byName.TryAdd(Path.GetFileName(f), f);
            }
            catch (Exception ex) { Log.Error("Relink scan " + root, ex); }
        }

        bool changed = false;
        foreach (var item in missing)
        {
            if (!byName.TryGetValue(Path.GetFileName(item.Target), out var found)) continue;
            Log.Info($"Relinked {item.Target} -> {found}");
            item.Target = found;
            // Only files in the drawer folders can go back to the Desktop on "Remove"; anything else is just a link.
            // A file another item already owns stays with that item.
            bool owned = Config.Drawers.SelectMany(d => d.Items).Any(i => i != item && string.Equals(i.Target, found, StringComparison.OrdinalIgnoreCase));
            if (owned || !found.StartsWith(AppPaths.Storage, StringComparison.OrdinalIgnoreCase)) item.OriginalPath = null;
            changed = true;
        }
        if (changed) _app.Config.Changed();
    }

    DrawerWindow Show(Drawer d)
    {
        var vm = new DrawerViewModel(d, _app.Config);
        var w = new DrawerWindow(vm, this);
        _windows.Add(w);
        w.Show();
        foreach (var item in vm.Items) _ = LoadIcon(item);
        return w;
    }

    public DrawerViewModel CreateDrawer(PixelRect? near = null, string title = "New drawer")
    {
        var d = new Drawer { Title = title, Bounds = FreeSpot(near) };
        Config.Drawers.Add(d);
        _app.Config.Changed();
        return Show(d).Vm;
    }

    /// <summary>"New drawer" from a menu: ask for the name first.</summary>
    public void NewDrawer(PixelRect? near = null)
    {
        if (Dialogs.Prompt("New drawer", "Name", "New drawer") is { Length: > 0 } name) CreateDrawer(near, name);
    }

    public bool Hidden { get; private set; }

    public void SetHidden(bool hidden)
    {
        Hidden = hidden;
        foreach (var w in _windows.Cast<Window>().Concat(_titles.Values)) w.Visibility = hidden ? Visibility.Hidden : Visibility.Visible;
        if (!hidden) ReattachAll();
    }

    /// <summary>
    /// Sorts everything on the user's Desktop into one drawer per category (Apps, Documents, …),
    /// optionally adding rules so new Desktop files keep being filed. Returns false when nothing was done.
    /// </summary>
    public bool TidyDesktop(bool welcome = false)
    {
        var entries = Directory.EnumerateFileSystemEntries(AppPaths.UserDesktop).Where(p =>
        {
            if (FileNaming.IsTempOrSystem(Path.GetFileName(p))) return false;
            try { return (File.GetAttributes(p) & (FileAttributes.Hidden | FileAttributes.System)) == 0; }
            catch { return false; }
        }).ToList();
        var groups = entries.GroupBy(p => DesktopCategories.Classify(Path.GetFileName(p), Directory.Exists(p)))
            .OrderBy(g => Array.IndexOf(DesktopCategories.Order, g.Key)).ToList();
        int shared = SafeCount(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));

        if (groups.Count == 0)
        {
            if (!welcome) Dialogs.Info("Tidy up Desktop", "Your Desktop is already tidy: there's nothing to sort.");
            return false;
        }

        var note = shared > 0
            ? $"\n\n{shared} shortcut(s) on the Desktop belong to all users and need admin rights to move, so they stay where they are."
            : "";
        var intro = welcome
            ? "Welcome to Drawers. It can sort what's on your Desktop into drawers right now. Files are moved into your Drawers data folder, and you can put any of them back with right-click → Remove."
            : "Everything on your Desktop will be sorted into these drawers. Files are moved into your Drawers data folder, and you can put any of them back with right-click → Remove.";
        var plan = string.Join("\n", groups.Select(g => $"{g.Key}: {g.Count()}"));
        if (Dialogs.Tidy(welcome ? "Welcome to Drawers" : "Tidy up Desktop", intro + note, plan, out bool keepSorted, welcome ? "Start empty" : "Cancel") is false)
            return false;

        PixelRect? near = null;
        foreach (var g in groups)
        {
            var vm = Drawers.FirstOrDefault(d => string.Equals(d.Title, g.Key, StringComparison.OrdinalIgnoreCase))
                     ?? CreateDrawer(near, g.Key);
            if (vm.Tint is null && CategoryTints.TryGetValue(g.Key, out var tint)) vm.Tint = tint;
            near = vm.Model.Bounds;
            Add(vm, g.Select(p => new AddRequest(Path: p)).ToList());
            if (keepSorted && DesktopCategories.RulePatterns(g.Key) is { } patterns
                && !Config.Rules.Any(r => r.TargetDrawerId == vm.Model.Id && r.SourceFolder == "Desktop"))
                Config.Rules.Add(new SortRule { SourceFolder = "Desktop", Patterns = patterns, TargetDrawerId = vm.Model.Id });
        }
        _app.Rules.Restart();
        _app.Config.Changed();
        return true;
    }

    static readonly Dictionary<string, string> CategoryTints = new()
    {
        [DesktopCategories.Folders] = "#FFD69A2F", [DesktopCategories.Documents] = "#FF2F7FD6",
        [DesktopCategories.Pictures] = "#FFD6458E", [DesktopCategories.Media] = "#FF8455D6",
        [DesktopCategories.Archives] = "#FF5A6070",
    };

    static int SafeCount(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.EnumerateFileSystemEntries(dir).Count(p => !FileNaming.IsTempOrSystem(Path.GetFileName(p))) : 0; }
        catch { return 0; }
    }

    /// <summary>First grid position (right of / below <paramref name="near"/>) that doesn't overlap another drawer.</summary>
    PixelRect FreeSpot(PixelRect? near)
    {
        var start = near ?? new PixelRect(0, 0, 0, 0);
        var probe = new RECT { Left = start.X, Top = start.Y, Right = start.X + 1, Bottom = start.Y + 1 };
        var work = Native.WorkAreaFor(probe);
        double s = Native.ScaleFor(work);
        int g = (int)Math.Round(Config.Settings.GridSize * s), gap = (int)Math.Round(8 * s);
        int w = Snapping.Snap((int)(360 * s), g) - gap, h = Snapping.Snap((int)(264 * s), g) - gap;
        bool Overlaps(int x, int y) => Config.Drawers.Any(d =>
            x < d.Bounds.Right + gap && d.Bounds.X < x + w + gap && y < d.Bounds.Bottom + gap && d.Bounds.Y < y + h + gap);
        for (int y = work.Top + 2 * g; y + h <= work.Bottom; y += g)
        for (int x = work.Left + 2 * g; x + w <= work.Right; x += g)
            if (!Overlaps(x, y)) return new PixelRect(x, y, w, h);
        return new PixelRect(work.Left + 2 * g, work.Top + 2 * g, w, h);
    }

    public void DeleteDrawer(DrawerViewModel vm)
    {
        int moved = vm.Model.Items.Count(i => i.IsMovedFromDesktop);
        var msg = moved > 0
            ? $"Delete “{vm.Title}”? Its {moved} Desktop file(s) will be put back on the Desktop."
            : $"Delete “{vm.Title}”? Apps and links in it are only removed from Drawers.";
        if (!Dialogs.Confirm("Delete drawer", msg, "Delete")) return;

        var failed = new List<string>();
        foreach (var it in vm.Model.Items.Where(i => i.IsMovedFromDesktop).ToList())
        {
            try { DesktopFiles.Restore(it); _app.Rules.Ignore(it.Target); }
            catch (Exception ex) { failed.Add(it.Name); Log.Error("Restore " + it.Target, ex); }
        }
        if (failed.Count > 0)
        {
            Dialogs.Error("Couldn't put these back on the Desktop, so the drawer was kept:\n" + string.Join("\n", failed));
            vm.SyncModel();
            return;
        }
        DesktopFiles.RemoveStorageIfEmpty(vm.Model);
        var w = _windows.First(x => x.Vm == vm);
        _windows.Remove(w);
        w.Close();
        RemoveFromGroup(vm.Model.Id, relayout: true);
        Config.Drawers.Remove(vm.Model);
        Config.Rules.RemoveAll(r => r.TargetDrawerId == vm.Model.Id);
        _app.Rules.Restart();
        _app.Config.Changed();
    }

    // ── Broken links ──────────────────────────────────────────────────

    DispatcherTimer? _linkTimer;

    /// <summary>Checks every item now and then every 5 minutes. Broken items are only marked, never removed.</summary>
    public void StartLinkChecks()
    {
        _ = CheckLinksAsync();
        _linkTimer = new DispatcherTimer(TimeSpan.FromMinutes(5), DispatcherPriority.Background, (_, _) => _ = CheckLinksAsync(refreshApps: true), Dispatcher.CurrentDispatcher);
        _linkTimer.Start();
    }

    public async Task CheckLinksAsync(bool refreshApps = false)
    {
        HashSet<string>? apps = null;
        try
        {
            var list = await _app.Apps.GetAppsAsync(refreshApps);
            // An empty/tiny list means the shell enumeration failed, not that every app was uninstalled.
            if (list.Count >= 10) apps = list.Select(a => a.ParsingName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) { Log.Error("App list for link check", ex); }
        foreach (var vm in Drawers)
            foreach (var item in vm.Items)
                item.IsBroken = IsBroken(item.Model, apps);
    }

    static bool IsBroken(DrawerItem m, HashSet<string>? apps) => m.Kind switch
    {
        ItemKind.File => !File.Exists(m.Target),
        ItemKind.Folder => !Directory.Exists(m.Target),
        ItemKind.App => apps is not null && !apps.Contains(m.Target) && !(Path.IsPathRooted(m.Target) && File.Exists(m.Target)),
        _ => false,
    };

    /// <summary>Right-click → Clear broken links: removes this drawer's broken items after a confirmation.</summary>
    public async void ClearBrokenLinks(DrawerViewModel vm)
    {
        try { await CheckLinksAsync(); } // don't act on a stale mark
        catch (Exception ex) { Log.Error("Link check", ex); return; }
        var broken = vm.Items.Where(i => i.IsBroken).ToList();
        if (broken.Count == 0)
        {
            Dialogs.Info("Clear broken links", $"Everything in “{vm.Title}” still works.");
            return;
        }
        var names = string.Join("\n", broken.Take(12).Select(i => "• " + i.Name)) + (broken.Count > 12 ? $"\n… and {broken.Count - 12} more" : "");
        if (!Dialogs.Confirm("Clear broken links", $"Remove {broken.Count} broken link(s) from “{vm.Title}”?\n\n{names}", "Remove")) return;
        foreach (var item in broken) vm.Remove(item);
    }

    // ── Items ─────────────────────────────────────────────────────────

    async Task LoadIcon(ItemViewModel item)
    {
        await item.LoadIconAsync(_app.Icons);
        if (item.Icon is null && item.Model.Kind == ItemKind.Website && Uri.TryCreate(item.Model.Target, UriKind.Absolute, out var uri))
        {
            var (_, icon) = await _app.Favicons.FetchAsync(uri);
            if (icon is not null) { item.Icon = icon.Image; item.Plate = icon.Dominant; }
        }
    }

    public void AddItem(DrawerViewModel vm, DrawerItem item, int index = int.MaxValue)
    {
        var ivm = new ItemViewModel(item);
        vm.Insert(ivm, index);
        _ = LoadIcon(ivm);
    }

    /// <summary>One thing to add to a drawer: a dropped/picked path, an installed app or a website.</summary>
    public sealed record AddRequest(string? Path = null, AppEntry? App = null, Uri? Url = null, string? Name = null);

    /// <summary>
    /// Adds items with the duplicate rules: something that opens the same thing as an item already in the drawer
    /// (or earlier in this batch) is not added and the original stays (a duplicate shortcut from the Desktop goes to the
    /// Recycle Bin, so it still leaves the Desktop). Different things with the same name are added only after one
    /// warning for the whole batch. Returns how many were added.
    /// </summary>
    public int Add(DrawerViewModel vm, IEnumerable<AddRequest> requests, int index = int.MaxValue)
    {
        var keys = vm.Items.Select(i => ItemIdentity.Key(i.Model)).ToHashSet();
        var names = vm.Items.Select(i => i.Model.Name).ToList();
        var plan = new List<(AddRequest Request, string Name, bool SameName)>();
        foreach (var r in requests)
        {
            string name, key;
            if (r.Path is { } p)
            {
                if (!File.Exists(p) && !Directory.Exists(p)) continue;
                (name, key) = (DesktopFiles.DisplayName(p), ItemIdentity.KeyOfPath(p));
            }
            else if (r.App is { } a) (name, key) = (a.Name, ItemIdentity.Key(new DrawerItem { Kind = ItemKind.App, Target = a.ParsingName }));
            else if (r.Url is { } u) (name, key) = (r.Name ?? UrlHelper.NameFromHost(u), Duplicates.Canonical(u.ToString()));
            else continue;

            if (!keys.Add(key))
            {
                Log.Info($"Duplicate not added to “{vm.Title}”: {r.Path ?? r.App?.ParsingName ?? r.Url?.ToString()}");
                if (r.Path is { } dup) RecycleDesktopDuplicate(dup);
                continue;
            }
            plan.Add((r, name, names.Any(n => Duplicates.SameName(n, name))));
            names.Add(name);
        }

        var clashes = plan.Where(x => x.SameName).Select(x => x.Name).Distinct().ToList();
        if (clashes.Count > 0)
        {
            var list = string.Join("\n", clashes.Take(12).Select(n => "• " + n)) + (clashes.Count > 12 ? $"\n… and {clashes.Count - 12} more" : "");
            bool addAnyway = Dialogs.Confirm("Same name already in this drawer",
                $"“{vm.Title}” already has something with the same name as:\n\n{list}\n\nThey open different things. Add them anyway?",
                "Add anyway", "Skip them");
            if (!addAnyway) plan.RemoveAll(x => x.SameName);
        }

        int added = 0;
        foreach (var (r, _, _) in plan)
        {
            try
            {
                bool ok = r.Path is { } p ? AddPathNow(vm, p, index)
                    : r.App is { } a ? AddAppNow(vm, a, index)
                    : AddWebsiteNow(vm, r.Url!, r.Name, index);
                if (!ok) continue;
                added++;
                if (index != int.MaxValue) index++;
            }
            catch (Exception ex) { Log.Error("Add " + (r.Path ?? r.App?.ParsingName ?? r.Url?.ToString()), ex); }
        }
        return added;
    }

    public bool AddPath(DrawerViewModel vm, string path, int index = int.MaxValue) => Add(vm, new[] { new AddRequest(Path: path) }, index) > 0;
    public void AddApp(DrawerViewModel vm, AppEntry app) => Add(vm, new[] { new AddRequest(App: app) });
    public void AddWebsite(DrawerViewModel vm, Uri url, string? name, int index = int.MaxValue) => Add(vm, new[] { new AddRequest(Url: url, Name: name) }, index);

    /// <summary>
    /// A duplicate shortcut dragged off the user's Desktop leaves it anyway: into the Recycle Bin. Done after the drop
    /// has finished, because Explorer (the drag source) misses changes made while its drag is still running and would
    /// keep showing a dead icon.
    /// </summary>
    static void RecycleDesktopDuplicate(string path)
    {
        // Shared-Desktop ones only once the user may change it (no prompt for a duplicate); otherwise they stay.
        if (!(DesktopFiles.IsOnUserDesktop(path) || DesktopFiles.IsOnSharedDesktop(path))
            || Path.GetExtension(path).ToLowerInvariant() is not (".lnk" or ".url")) return;
        Application.Current.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () =>
        {
            if (Shell.Recycle(path)) Log.Info("Recycled duplicate Desktop shortcut " + path);
            else Log.Info("Couldn't recycle duplicate Desktop shortcut " + path);
        });
    }

    /// <summary>Adds a file/folder. Desktop entries are moved into the drawer folder.</summary>
    bool AddPathNow(DrawerViewModel vm, string path, int index)
    {
        // Dropping a file that lives in another drawer's folder: treat as a move between drawers.
        foreach (var other in Drawers.Where(d => d != vm))
        {
            var existing = other.Items.FirstOrDefault(i => string.Equals(i.Model.Target, path, StringComparison.OrdinalIgnoreCase));
            if (existing is not null) { MoveItem(other.Model.Id, existing.Model.Id, vm, index, askOnSameName: false); return true; }
        }
        AddItem(vm, DesktopFiles.CreateItem(path, vm.Model), index);
        return true;
    }

    bool AddAppNow(DrawerViewModel vm, AppEntry app, int index)
    {
        AddItem(vm, new DrawerItem { Kind = ItemKind.App, Name = app.Name, Target = app.ParsingName }, index);
        return true;
    }

    bool AddWebsiteNow(DrawerViewModel vm, Uri url, string? name, int index)
    {
        var item = new DrawerItem { Kind = ItemKind.Website, Name = name ?? UrlHelper.NameFromHost(url), Target = url.ToString() };
        var ivm = new ItemViewModel(item);
        vm.Insert(ivm, index);
        _ = FillWebsite(vm, ivm, url, renameFromTitle: name is null);
        return true;
    }

    async Task FillWebsite(DrawerViewModel vm, ItemViewModel ivm, Uri url, bool renameFromTitle)
    {
        var (title, icon) = await _app.Favicons.FetchAsync(url);
        if (icon is not null) { ivm.Icon = icon.Image; ivm.Plate = icon.Dominant; }
        if (renameFromTitle && title is not null) { ivm.Rename(ShortTitle(title)); vm.Touch(); }
    }

    /// <summary>"GitHub · Build and ship software" → "GitHub".</summary>
    public static string ShortTitle(string title)
    {
        foreach (var sep in new[] { " | ", " - ", " – ", " — ", " · ", ": " })
        {
            int i = title.IndexOf(sep, StringComparison.Ordinal);
            if (i > 1) { title = title[..i]; break; }
        }
        return title.Length > 40 ? title[..40].Trim() + "…" : title.Trim();
    }

    public void MoveItem(Guid fromDrawer, Guid itemId, DrawerViewModel to, int index, bool askOnSameName = true)
    {
        var from = Drawers.FirstOrDefault(d => d.Model.Id == fromDrawer);
        var ivm = from?.Items.FirstOrDefault(i => i.Model.Id == itemId);
        if (from is null || ivm is null) return;
        if (from == to) { to.Move(ivm, index); return; }
        var key = ItemIdentity.Key(ivm.Model);
        if (to.Items.Any(i => ItemIdentity.Key(i.Model) == key))
        {
            // Already there: the original stays, the moved duplicate goes.
            from.Remove(ivm);
            RecycleStoredDuplicate(ivm.Model);
            return;
        }
        if (askOnSameName && to.Items.FirstOrDefault(i => Duplicates.SameName(i.Model.Name, ivm.Model.Name)) is { } same
            && !Dialogs.Confirm("Same name already in this drawer",
                $"“{to.Title}” already has “{same.Name}”, which opens something different. Move “{ivm.Name}” there anyway?", "Move anyway", "Cancel"))
            return;
        DesktopFiles.Transfer(ivm.Model, to.Model);
        from.Remove(ivm);
        to.Insert(ivm, index);
    }

    /// <summary>
    /// A removed duplicate's own copy in the drawer folders (a shortcut moved off the Desktop) goes to the Recycle Bin,
    /// unless another item still uses that file.
    /// </summary>
    void RecycleStoredDuplicate(DrawerItem item)
    {
        if (item.Kind != ItemKind.File || !item.Target.StartsWith(AppPaths.Storage, StringComparison.OrdinalIgnoreCase)) return;
        if (Config.Drawers.SelectMany(d => d.Items).Any(i => i != item && string.Equals(i.Target, item.Target, StringComparison.OrdinalIgnoreCase))) return;
        if (File.Exists(item.Target) && Shell.Recycle(item.Target)) Log.Info("Recycled duplicate " + item.Target);
    }

    /// <summary>Earlier versions let the same thing into a drawer twice: keep the first, drop the rest (once, at start).</summary>
    void RemoveDuplicates()
    {
        bool changed = false;
        foreach (var d in Config.Drawers)
        {
            var later = Duplicates.LaterDuplicates(d.Items.Select(ItemIdentity.Key).ToList());
            foreach (var i in Enumerable.Reverse(later))
            {
                var dup = d.Items[i];
                d.Items.RemoveAt(i);
                Log.Info($"Removed duplicate “{dup.Name}” from “{d.Title}” ({dup.Target})");
                RecycleStoredDuplicate(dup);
                changed = true;
            }
        }
        if (changed) _app.Config.Changed();
    }

    public void RemoveItem(DrawerViewModel vm, ItemViewModel item)
    {
        try
        {
            bool moved = item.Model.IsMovedFromDesktop;
            DesktopFiles.Restore(item.Model);
            if (moved) _app.Rules.Ignore(item.Model.Target);
        }
        catch (Exception ex)
        {
            Log.Error("Restore " + item.Model.Target, ex);
            Dialogs.Error($"Couldn't put “{item.Name}” back on the Desktop: {ex.Message}");
            return;
        }
        vm.Remove(item);
    }

    public void Launch(DrawerViewModel vm, ItemViewModel item, bool asAdmin)
    {
        var m = item.Model;
        if (m.Kind is ItemKind.File or ItemKind.Folder && !File.Exists(m.Target) && !Directory.Exists(m.Target))
        {
            if (Dialogs.Confirm("Not found", $"“{item.Name}” no longer exists at\n{m.Target}\n\nRemove it from the drawer?", "Remove"))
                vm.Remove(item);
            return;
        }
        try
        {
            Launcher.Open(m, asAdmin);
            if (vm.Sort == SortMode.MostUsed) vm.Resort();
            vm.Touch();
        }
        catch (Exception ex)
        {
            Log.Error("Launch " + m.Target, ex);
            Dialogs.Error($"Couldn't open “{item.Name}”: {ex.Message}");
        }
    }

    // ── Windows ───────────────────────────────────────────────────────

    public void OpenPicker(DrawerViewModel vm)
    {
        _picker?.Close();
        _picker = new PickerWindow(vm, this);
        _picker.Closed += (_, _) => _picker = null;
        _picker.Show();
        _picker.Activate();
    }

    public void OpenRules()
    {
        if (_rules is not null) { _rules.Activate(); return; }
        _rules = new RulesWindow(this);
        _rules.Closed += (_, _) => _rules = null;
        _rules.Show();
        _rules.Activate();
    }

    /// <summary>Replaces a drawer's window with a fresh one (needed when transparency flips).</summary>
    public void Rebuild(DrawerWindow old)
    {
        int i = _windows.IndexOf(old);
        if (i < 0) return;
        var w = new DrawerWindow(old.Vm, this);
        _windows[i] = w;
        w.Show();
        if (Hidden) w.Visibility = Visibility.Hidden;
        old.Close();
    }

    public void ReattachAll()
    {
        foreach (var w in _windows) w.Attach();
        foreach (var t in _titles.Values) t.Attach();
    }

    public void LockChanged()
    {
        foreach (var w in _windows) w.OnLockChanged();
    }

    /// <summary>Called by the rules engine when it filed a new file.</summary>
    public void OnRuleFiled(Drawer drawer, DrawerItem item)
    {
        var vm = Drawers.FirstOrDefault(d => d.Model == drawer);
        if (vm is null) return;
        var key = ItemIdentity.Key(item);
        if (vm.Items.Any(i => ItemIdentity.Key(i.Model) == key)) { RecycleStoredDuplicate(item); return; }
        AddItem(vm, item);
    }
}

public static class DropData
{
    /// <summary>Extracts an http(s) URL from a browser drag (link, address bar or plain text).</summary>
    public static bool TryGetUrl(IDataObject data, out Uri url)
    {
        url = null!;
        string? text = null;
        try
        {
            if (data.GetDataPresent("UniformResourceLocatorW") && data.GetData("UniformResourceLocatorW") is MemoryStream ms)
                text = Encoding.Unicode.GetString(ms.ToArray()).TrimEnd('\0');
            else if (data.GetDataPresent(DataFormats.UnicodeText))
                text = data.GetData(DataFormats.UnicodeText) as string;
        }
        catch { return false; }
        text = text?.Trim().Split('\n')[0].Trim();
        return !string.IsNullOrEmpty(text) && text.StartsWith("http", StringComparison.OrdinalIgnoreCase) && UrlHelper.TryNormalize(text, out url);
    }
}
