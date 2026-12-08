using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawers.Services;
using H.NotifyIcon;

namespace Drawers;

public partial class App : Application
{
    public static new App Current => (App)Application.Current;

    // App-wide singletons.
    public ConfigService Config { get; private set; } = null!;
    public ShellWorker Shell { get; private set; } = null!;
    public IconService Icons { get; private set; } = null!;
    public AppCatalog Apps { get; private set; } = null!;
    public FaviconService Favicons { get; private set; } = null!;
    public WallpaperService Wallpaper { get; } = new();
    public RulesEngine Rules { get; private set; } = null!;
    public DrawerManager Drawers { get; private set; } = null!;

    TaskbarIcon? _tray;
    Mutex? _single;
    DispatcherTimer? _wallpaperTimer;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.FirstOrDefault() == "--remove-shared")
        {
            Shutdown(DesktopFiles.RemoveShared(e.Args.Skip(1)));
            return;
        }
        if (e.Args.Contains("--moved-count") || e.Args.Contains("--restore-desktop") || e.Args.Contains("--import-data"))
        {
            Shutdown(Maintenance(e.Args));
            return;
        }
        if (e.Args.Contains("--exit"))
        {
            Shutdown(RequestExit());
            return;
        }
        _single = new Mutex(true, SingleInstanceName, out bool first);
        if (!first) { Shutdown(); return; }
        ListenForExit();

        DispatcherUnhandledException += (_, ex) => { Log.Error("Unhandled UI exception", ex.Exception); ex.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log.Error("Unhandled exception", ex.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log.Error("Unobserved task", ex.Exception); ex.SetObserved(); };

        AppPaths.MigrateLegacyConfig();
        Config = new ConfigService();
        // Sign-out / shutdown: write pending changes before Windows ends the process.
        SessionEnding += (_, _) => Config.SaveNow();
        // The installer may have set "Start with Windows"; the registry is the source of truth.
        Config.Config.Settings.StartWithWindows = StartupRegistration.IsEnabled();
        if (Config.Config.Settings.StartWithWindows) StartupRegistration.Apply(true); // refresh path after a move/upgrade
        Shell = new ShellWorker();
        Icons = new IconService(Shell);
        Apps = new AppCatalog(Shell);
        Favicons = new FaviconService(Icons);
        Drawers = new DrawerManager(this);
        Rules = new RulesEngine(Config, Dispatcher);
        Rules.ItemFiled += Drawers.OnRuleFiled;

        // Intro animation for a manual start only: not at sign-in, not with --nosplash.
        bool skipSplash = e.Args.Contains(StartupRegistration.AutostartArg) || e.Args.Contains("--nosplash");
        Branding.SplashWindow.Run(new Branding.DrawersLogo(), StartDrawers, skipSplash);
    }

    void StartDrawers()
    {
        Wallpaper.Refresh();
        Drawers.ShowAll();
        Drawers.StartLinkChecks();
        Rules.Restart();
        if (Config.Config.Drawers.Count == 0)
        {
            // First run: offer to sort the Desktop, otherwise start with one empty drawer.
            bool tidied = false;
            try { tidied = Drawers.TidyDesktop(welcome: true); }
            catch (Exception ex) { Log.Error("First-run tidy", ex); }
            if (!tidied) Drawers.CreateDrawer(title: "Drawers");
        }
        _ = Apps.GetAppsAsync(); // warm the picker
        CreateTray();
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(OfferOtherSettings));
        Log.Info($"Started with {Config.Config.Drawers.Count} drawer(s)");
    }

    public void RefreshWallpaperSoon()
    {
        _wallpaperTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(900), DispatcherPriority.Background, (_, _) =>
        {
            _wallpaperTimer!.Stop();
            Wallpaper.Refresh();
        }, Dispatcher);
        _wallpaperTimer.Stop();
        _wallpaperTimer.Start();
    }

    void CreateTray()
    {
        var settings = Config.Config.Settings;
        var menu = new ContextMenu();
        MenuItem Item(string header, Action click, bool? check = null)
        {
            var mi = new MenuItem { Header = header, IsChecked = check ?? false };
            mi.Click += (_, _) => click();
            menu.Items.Add(mi);
            return mi;
        }
        Item("New drawer…", () => Drawers.NewDrawer());
        Item("Tidy up Desktop…", () => Drawers.TidyDesktop());
        Item("Sorting rules…", () => Drawers.OpenRules());
        menu.Items.Add(new Separator());
        MenuItem? lockItem = null, startItem = null, hideItem = null;
        hideItem = Item("Hide drawers", () =>
        {
            Drawers.SetHidden(!Drawers.Hidden);
            hideItem!.IsChecked = Drawers.Hidden;
        });
        lockItem = Item("Lock layout", () =>
        {
            settings.LockLayout = !settings.LockLayout;
            lockItem!.IsChecked = settings.LockLayout;
            Drawers.LockChanged();
            Config.Changed();
        }, settings.LockLayout);
        startItem = Item("Start with Windows", () =>
        {
            settings.StartWithWindows = !settings.StartWithWindows;
            startItem!.IsChecked = settings.StartWithWindows;
            StartupRegistration.Apply(settings.StartWithWindows);
            Config.Changed();
        }, settings.StartWithWindows);
        Item("Open Desktop files folder", () => { Directory.CreateDirectory(AppPaths.Storage); Launcher.OpenFolder(AppPaths.Storage); });
        Item("Restore settings from backup…", RestoreBackup);
        menu.Items.Add(new Separator());
        Item("Exit", Shutdown);

        var version = typeof(App).Assembly.GetName().Version;
        _tray = new TaskbarIcon
        {
            ToolTipText = $"Drawers {version?.ToString(3)}",
            IconSource = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/Drawers.ico")),
            ContextMenu = menu,
            MenuActivation = H.NotifyIcon.Core.PopupActivationMode.LeftOrRightClick,
        };
        _tray.ForceCreate(enablesEfficiencyMode: false);
    }

    /// <summary>
    /// Headless helpers for the uninstaller. --moved-count: exit code = files moved off the Desktop.
    /// --restore-desktop: puts them all back; exit code = how many couldn't be restored.
    /// --import-data &lt;old folder&gt;: moves an old data folder into this one; exit code = failures.
    /// "--data &lt;folder&gt;" picks which data folder these act on.
    /// </summary>
    static int Maintenance(string[] args)
    {
        int import = Array.IndexOf(args, "--import-data");
        if (import >= 0) return import + 1 < args.Length ? ImportData(args[import + 1]) : 1;

        var store = new Core.ConfigStore(AppPaths.Config);
        var config = store.Load();
        var moved = config.Drawers.SelectMany(d => d.Items).Where(i => i.IsMovedFromDesktop).ToList();
        if (!args.Contains("--restore-desktop")) return moved.Count;
        int failed = 0;
        foreach (var item in moved)
        {
            try { DesktopFiles.Restore(item); }
            catch (Exception ex) { failed++; Log.Error("Restore " + item.Target, ex); }
        }
        foreach (var d in config.Drawers) DesktopFiles.RemoveStorageIfEmpty(d);
        try { store.Save(config); } catch (Exception ex) { Log.Error("Saving after restore", ex); }
        Log.Info($"Restored {moved.Count - failed} Desktop file(s), {failed} failed");
        return failed;
    }

    /// <summary>Moves everything from an old data folder into <see cref="AppPaths.DataRoot"/> and fixes stored paths.</summary>
    static int ImportData(string from)
    {
        if (AppPaths.DataRoot is not { } to) return 1;
        from = Path.GetFullPath(from).TrimEnd('\\');
        to = to.TrimEnd('\\');
        if (!Directory.Exists(from) || Core.FileNaming.SameDirectory(from, to)) return 0;
        if (to.StartsWith(from + "\\", StringComparison.OrdinalIgnoreCase)) return 1; // new folder inside the old one

        int failed = 0;
        MoveInto(from, to, ref failed);
        var store = new Core.ConfigStore(AppPaths.Config);
        var config = store.Load();
        foreach (var item in config.Drawers.SelectMany(d => d.Items))
            if (item.Target.StartsWith(from + "\\", StringComparison.OrdinalIgnoreCase))
                item.Target = to + item.Target[from.Length..];
        store.Save(config);
        Log.Info($"Imported data from {from}, {failed} failed");
        return failed;
    }

    static void MoveInto(string src, string dst, ref int failed)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
        {
            try { File.Move(f, Path.Combine(dst, Path.GetFileName(f)), overwrite: true); }
            catch (Exception ex) { failed++; Log.Error("Import " + f, ex); }
        }
        foreach (var d in Directory.GetDirectories(src))
        {
            MoveInto(d, Path.Combine(dst, Path.GetFileName(d)), ref failed);
            try { Directory.Delete(d); } catch { /* not empty: something failed and stays put */ }
        }
    }

    /// <summary>
    /// Picks a saved settings file (the automatic snapshots, a .bak, or any Drawers config.json), swaps it in and
    /// restarts. The current settings are snapshotted first, so a restore can itself be undone.
    /// </summary>
    void RestoreBackup()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Restore Drawers settings",
            InitialDirectory = Directory.Exists(Config.BackupDir) ? Config.BackupDir : Path.GetDirectoryName(AppPaths.Config),
            Filter = "Drawers settings (*.json;*.bak)|*.json;*.bak|All files|*.*",
        };
        if (dlg.ShowDialog() != true) return;

        if (ConfigService.Read(dlg.FileName) is not { } picked)
        {
            Views.Dialogs.Error("That file isn't a Drawers settings file.");
            return;
        }
        if (!Views.Dialogs.Confirm("Restore settings",
                $"Replace your current drawers with the {Describe(picked)} in this backup?\n\n" +
                "Your current settings are kept as a backup first. Drawers restarts to load them.", "Restore"))
            return;
        RestoreAndRestart(picked, dlg.FileName);
    }

    static string Describe(Core.DrawersConfig c) =>
        $"{c.Drawers.Count} drawer(s) ({string.Join(", ", c.Drawers.Take(8).Select(d => d.Title))}{(c.Drawers.Count > 8 ? ", …" : "")})";

    /// <summary>
    /// Settings left by another copy of Drawers (an older or portable build without a data folder) are never ignored
    /// silently: they go into the backups and the user is asked once whether to use them.
    /// </summary>
    void OfferOtherSettings()
    {
        try
        {
            if (AppPaths.OtherConfig is not { } other || !File.Exists(other)) return;
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(File.ReadAllBytes(other)));
            var settings = Config.Config.Settings;
            if (settings.OtherSettingsSeen == hash) return;
            if (ConfigService.Read(other) is not { Drawers.Count: > 0 } found) return;

            // Keep a copy where "Restore settings from backup…" looks, whatever the answer.
            Directory.CreateDirectory(Config.BackupDir);
            File.Copy(other, Path.Combine(Config.BackupDir, $"config-{File.GetLastWriteTime(other):yyyyMMdd-HHmmss}-found-other-copy.json"), overwrite: true);
            var current = Config.Config;
            bool use = Views.Dialogs.Confirm("Settings from another copy of Drawers",
                $"Drawers found settings from another copy of Drawers in\n{Path.GetDirectoryName(other)}\n" +
                $"(last saved {File.GetLastWriteTime(other):g}): {Describe(found)}.\n\n" +
                $"You're using {Describe(current)} now.\n\nUse the found settings instead? Your current ones are kept as a backup either way.",
                "Use found settings", "Keep current");
            settings.OtherSettingsSeen = hash;
            if (!use) { Config.Changed(); return; }
            found.Settings.OtherSettingsSeen = hash;
            RestoreAndRestart(found, other);
        }
        catch (Exception ex) { Log.Error("Offering other settings", ex); }
    }

    void RestoreAndRestart(Core.DrawersConfig config, string source)
    {
        Config.RestoreFrom(config, source);
        // Hand over to a fresh copy: release the single-instance lock first so it can start.
        _single?.ReleaseMutex();
        _single?.Dispose();
        _single = null;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
        {
            Arguments = string.Join(" ", Environment.GetCommandLineArgs().Skip(1).Select(a => a.Contains(' ') ? $"\"{a}\"" : a)),
            UseShellExecute = false,
        });
        Shutdown();
    }

    const string SingleInstanceName = @"Local\Drawers.SingleInstance";
    const string ExitEventName = @"Local\Drawers.Exit";

    /// <summary>The running copy waits for this signal and then quits normally (saving first).</summary>
    void ListenForExit()
    {
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        new Thread(() =>
        {
            signal.WaitOne();
            Dispatcher.BeginInvoke(() => { Log.Info("Exit requested"); Shutdown(); });
        }) { IsBackground = true, Name = "Exit listener" }.Start();
    }

    /// <summary>
    /// --exit (used by the installer): asks a running Drawers to save and quit, and waits until it has.
    /// Exit code 0 = nothing running any more, 1 = it is still running.
    /// </summary>
    static int RequestExit()
    {
        if (!EventWaitHandle.TryOpenExisting(ExitEventName, out var signal)) return 0;
        using (signal) signal.Set();
        using var single = new Mutex(false, SingleInstanceName);
        try
        {
            if (!single.WaitOne(TimeSpan.FromSeconds(10))) return 1;
            single.ReleaseMutex();
        }
        catch (AbandonedMutexException) { /* it ended without releasing: gone either way */ }
        return 0;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (Config is not null) Config.SaveNow();
        _tray?.Dispose();
        Rules?.Dispose();
        Shell?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }
}
