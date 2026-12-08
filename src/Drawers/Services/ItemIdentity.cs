using System.Collections.Concurrent;
using Drawers.Core;
using Drawers.Interop;

namespace Drawers.Services;

/// <summary>
/// What an item actually opens, so "Steam.lnk", the Steam app entry and C:\…\steam.exe count as the same thing.
/// Shortcut targets are cached per file version.
/// </summary>
public static class ItemIdentity
{
    static readonly ConcurrentDictionary<string, (DateTime Stamp, string Key)> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static string Key(DrawerItem item) => Duplicates.Canonical(item.Kind switch
    {
        ItemKind.App => ExpandKnownFolder(item.Target),
        ItemKind.File => FileKey(item.Target),
        _ => item.Target,
    });

    /// <summary>A file/folder path as it would be added (before a Desktop file is moved into the drawer).</summary>
    public static string KeyOfPath(string path) => Duplicates.Canonical(Directory.Exists(path) ? path : FileKey(path));

    static string FileKey(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".lnk" or ".url") || !File.Exists(path)) return path;
        var stamp = File.GetLastWriteTimeUtc(path);
        if (Cache.TryGetValue(path, out var hit) && hit.Stamp == stamp) return hit.Key;
        var key = (ext == ".url" ? UrlOf(path) : Shell.ShortcutTarget(path) is { } t ? ExpandKnownFolder(t) : null) ?? path;
        Cache[path] = (stamp, key);
        return key;
    }

    static string? UrlOf(string urlFile)
    {
        try
        {
            foreach (var line in File.ReadLines(urlFile))
                if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) return line[4..].Trim();
        }
        catch (Exception ex) { Log.Error("Reading " + urlFile, ex); }
        return null;
    }

    /// <summary>App list entries for Win32 apps look like "{known-folder-guid}\Vendor\app.exe".</summary>
    static string ExpandKnownFolder(string target)
    {
        if (target.Length > 39 && target[0] == '{' && target[37] == '}' && target[38] == '\\'
            && Guid.TryParse(target[..38], out var id) && Shell.KnownFolderPath(id) is { } root)
            return Path.Combine(root, target[39..]);
        return target;
    }
}
