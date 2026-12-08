using System.Collections.Concurrent;
using System.Windows.Threading;
using Drawers.Core;
using Microsoft.Win32;

namespace Drawers.Services;

public static class AppPaths
{
    /// <summary>
    /// Data folder chosen in the installer, read from "drawers.datadir" next to Drawers.exe
    /// ("--data &lt;folder&gt;" on the command line overrides it, for the installer's helper runs).
    /// Null (no file / unusable path) keeps the per-user defaults under %APPDATA% / %USERPROFILE%.
    /// </summary>
    public static readonly string? DataRoot = ReadDataRoot();

    static string? ReadDataRoot()
    {
        try
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "--data");
            string? raw = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
            var file = Path.Combine(AppContext.BaseDirectory, "drawers.datadir");
            if (raw is null && File.Exists(file)) raw = File.ReadAllText(file);
            if (raw is null) return null;
            var p = Environment.ExpandEnvironmentVariables(raw.Trim());
            if (p.Length == 0) return null;
            if (!Path.IsPathRooted(p)) p = Path.Combine(AppContext.BaseDirectory, p);
            Directory.CreateDirectory(p);
            return Path.GetFullPath(p);
        }
        catch { return null; }
    }

    static string LegacyRoaming => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Drawers");

    public static string Roaming => DataRoot ?? LegacyRoaming;
    public static string Local => DataRoot is { } d ? Path.Combine(d, "cache")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Drawers");
    public static string IconCache => Path.Combine(Local, "icons");
    public static string Config => Path.Combine(Roaming, "config.json");
    public static string Log => Path.Combine(Local, "drawers.log");
    /// <summary>Where files moved off the Desktop live: &lt;data&gt;\Desktop files\&lt;drawer&gt; (or %USERPROFILE%\Drawers).</summary>
    public static string Storage => DataRoot is { } d ? Path.Combine(d, "Desktop files")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Drawers");
    public static string UserDesktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    /// <summary>
    /// Settings of a Drawers copy without a data folder (portable/older builds) when this copy has its own data
    /// folder; null otherwise.
    /// </summary>
    public static string? OtherConfig => DataRoot is null ? null : Path.Combine(LegacyRoaming, "config.json");

    /// <summary>First run with a data folder: carry over drawers from a previous per-user setup.</summary>
    public static void MigrateLegacyConfig()
    {
        if (DataRoot is null || File.Exists(Config)) return;
        var old = Path.Combine(LegacyRoaming, "config.json");
        try { if (File.Exists(old)) File.Copy(old, Config); }
        catch (Exception ex) { Services.Log.Error("Migrating config", ex); }
    }
}

public static class Log
{
    static readonly object Gate = new();

    public static void Info(string msg) => Write("INFO", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERROR", ex is null ? msg : $"{msg}: {ex}");

    static void Write(string level, string msg)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.Local);
                var fi = new FileInfo(AppPaths.Log);
                if (fi.Exists && fi.Length > 1_000_000) fi.Delete();
                File.AppendAllText(AppPaths.Log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {msg}{Environment.NewLine}");
            }
        }
        catch { /* logging must never crash the app */ }
    }
}

/// <summary>Single STA thread for shell COM calls (enumeration, icon extraction).</summary>
public sealed class ShellWorker : IDisposable
{
    readonly BlockingCollection<Action> _queue = new();
    readonly Thread _thread;

    public ShellWorker()
    {
        _thread = new Thread(() =>
        {
            foreach (var work in _queue.GetConsumingEnumerable())
            {
                try { work(); } catch (Exception ex) { Log.Error("Shell worker", ex); }
            }
        }) { IsBackground = true, Name = "ShellWorker" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public Task<T> Run<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(() =>
        {
            try { tcs.SetResult(func()); } catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    public void Dispose() => _queue.CompleteAdding();
}

/// <summary>Owns the config and saves it (debounced) whenever something changes.</summary>
public sealed class ConfigService
{
    readonly ConfigStore _store = new(AppPaths.Config);
    readonly DispatcherTimer _timer;

    public DrawersConfig Config { get; }

    public string BackupDir => _store.BackupDir;
    /// <summary>Set while a backup is being restored: the old state in memory must not be written back.</summary>
    public bool Frozen { get; private set; }

    public ConfigService()
    {
        Config = _store.Load();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _timer.Tick += (_, _) => SaveNow();
        TrySnapshot("start");
    }

    public void Changed()
    {
        _timer.Stop();
        _timer.Start();
    }

    public void SaveNow()
    {
        _timer.Stop();
        if (Frozen) return;
        try
        {
            _store.Save(Config);
            // Rolling history: at most one snapshot every 30 minutes while things change.
            if (_store.LastSnapshot() is not { } last || DateTime.Now - last > TimeSpan.FromMinutes(30)) TrySnapshot();
        }
        catch (Exception ex) { Log.Error("Saving config", ex); }
    }

    void TrySnapshot(string tag = "")
    {
        try { _store.Snapshot(tag); }
        catch (Exception ex) { Log.Error("Config snapshot", ex); }
    }

    /// <summary>
    /// Writes <paramref name="restored"/> as the config (after snapshotting the current one) and stops saving, so the
    /// old state still in memory can't overwrite it before the restart.
    /// </summary>
    public void RestoreFrom(DrawersConfig restored, string source)
    {
        SaveNow();
        _store.Snapshot("before-restore");
        _store.Save(restored);
        Frozen = true;
        Log.Info("Restored config from " + source);
    }

    /// <summary>Reads a settings file; null when it isn't one.</summary>
    public static DrawersConfig? Read(string file)
    {
        try { return ConfigStore.Migrate(System.Text.Json.JsonSerializer.Deserialize<DrawersConfig>(File.ReadAllText(file), ConfigStore.Json)!); }
        catch (Exception ex) { Log.Error("Reading settings " + file, ex); return null; }
    }
}

public static class StartupRegistration
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    /// <summary>Marks a start at sign-in (no intro animation then).</summary>
    public const string AutostartArg = "--autostart";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue("Drawers") is string;
    }

    public static void Apply(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key is null) return;
        if (enabled) key.SetValue("Drawers", $"\"{Environment.ProcessPath}\" {AutostartArg}");
        else key.DeleteValue("Drawers", throwOnMissingValue: false);
    }
}
