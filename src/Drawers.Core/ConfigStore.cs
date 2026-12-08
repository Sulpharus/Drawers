using System.Text.Json;
using System.Text.Json.Serialization;

namespace Drawers.Core;

/// <summary>Loads and atomically saves <see cref="DrawersConfig"/> as JSON, keeping one backup.</summary>
public sealed class ConfigStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string Path { get; }
    string BackupPath => Path + ".bak";
    /// <summary>Timestamped snapshots (config-yyyyMMdd-HHmmss.json) next to the config.</summary>
    public string BackupDir => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, "backups");
    public const int SnapshotsKept = 30;

    /// <summary>Exact text last read from or written to <see cref="Path"/>; null before the first load.</summary>
    string? _known;

    public ConfigStore(string path) => Path = path;

    public DrawersConfig Load()
    {
        foreach (var candidate in new[] { Path, BackupPath })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                var text = File.ReadAllText(candidate);
                var cfg = JsonSerializer.Deserialize<DrawersConfig>(text, Json);
                if (cfg is null) continue;
                if (candidate == Path) _known = text;
                return Migrate(cfg);
            }
            catch (JsonException) { /* corrupt: try the backup */ }
        }
        return new DrawersConfig();
    }

    /// <summary>
    /// Copies the config on disk into <see cref="BackupDir"/> (tagged with <paramref name="tag"/>) and keeps the newest
    /// <see cref="SnapshotsKept"/> snapshots. Returns the snapshot path, or null when there was nothing to copy.
    /// </summary>
    public string? Snapshot(string tag = "")
    {
        if (!File.Exists(Path)) return null;
        Directory.CreateDirectory(BackupDir);
        var name = $"config-{DateTime.Now:yyyyMMdd-HHmmss}{(tag.Length > 0 ? "-" + tag : "")}.json";
        var file = System.IO.Path.Combine(BackupDir, name);
        File.Copy(Path, file, overwrite: true);
        foreach (var old in new DirectoryInfo(BackupDir).GetFiles("config-*.json").OrderByDescending(f => f.Name).Skip(SnapshotsKept))
            old.Delete();
        return file;
    }

    /// <summary>The newest snapshot's time, or null when there is none.</summary>
    public DateTime? LastSnapshot() => Directory.Exists(BackupDir)
        ? new DirectoryInfo(BackupDir).GetFiles("config-*.json").Select(f => (DateTime?)f.LastWriteTime).Max()
        : null;

    /// <summary>Upgrades configs written by older versions.</summary>
    public static DrawersConfig Migrate(DrawersConfig cfg)
    {
        // v2: centered icons became the default; v1 stored "Left" only because it was the old default.
        if (cfg.Version < 2)
            foreach (var d in cfg.Drawers.Where(d => d.Align == ItemAlignment.Left)) d.Align = ItemAlignment.Center;
        cfg.Version = DrawersConfig.CurrentVersion;
        return cfg;
    }

    public void Save(DrawersConfig config)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        // Someone else changed the file since we loaded it (a restore, another copy of Drawers, a hand edit):
        // keep their version before ours replaces it.
        if (File.Exists(Path) && File.ReadAllText(Path) != _known) Snapshot("replaced");
        var text = JsonSerializer.Serialize(config, Json);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, text);
        if (File.Exists(Path)) File.Replace(tmp, Path, BackupPath, ignoreMetadataErrors: true);
        else File.Move(tmp, Path);
        _known = text;
    }
}
