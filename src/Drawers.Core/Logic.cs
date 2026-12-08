using System.Text.RegularExpressions;

namespace Drawers.Core;

public static class Snapping
{
    public static int Snap(int value, int grid, int origin = 0)
        => grid <= 1 ? value : origin + (int)Math.Round((value - origin) / (double)grid) * grid;

    /// <summary>Snap a size so the far edge lands on the grid, never below <paramref name="min"/>.</summary>
    public static int SnapSize(int start, int size, int grid, int origin, int min)
        => Math.Max(min, Snap(start + size, grid, origin) - start);
}

public static class Glob
{
    public static string[] SplitPatterns(string patterns)
        => patterns.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static bool IsMatch(string fileName, string patterns)
    {
        foreach (var p in SplitPatterns(patterns))
        {
            var rx = "^" + Regex.Escape(p).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            if (Regex.IsMatch(fileName, rx, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return true;
        }
        return false;
    }
}

public static class FileNaming
{
    static readonly HashSet<string> TempExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".crdownload", ".part", ".partial", ".tmp", ".download", ".opdownload" };

    /// <summary>"name.ext" → "name (2).ext" … until <paramref name="exists"/> is false.</summary>
    public static string UniquePath(string directory, string fileName, Func<string, bool> exists)
    {
        var path = Path.Combine(directory, fileName);
        if (!exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (int n = 2; ; n++)
        {
            path = Path.Combine(directory, $"{stem} ({n}){ext}");
            if (!exists(path)) return path;
        }
    }

    public static string SanitizeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(clean) ? "Drawer" : clean;
    }

    public static bool IsTempOrSystem(string fileName)
        => TempExtensions.Contains(Path.GetExtension(fileName))
           || fileName.StartsWith("~$", StringComparison.Ordinal)
           || fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
           || fileName.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase);

    public static bool SameDirectory(string a, string b)
        => string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Buckets used by "Tidy up Desktop": one drawer per category that has something in it.</summary>
public static class DesktopCategories
{
    public const string Apps = "Apps", Folders = "Folders", Documents = "Documents", Pictures = "Pictures",
        Media = "Media", Archives = "Archives", Other = "Other";

    public static readonly string[] Order = { Apps, Folders, Documents, Pictures, Media, Archives, Other };

    static readonly (string Category, string Patterns)[] ByExtension =
    {
        (Apps, "*.lnk; *.url; *.appref-ms; *.exe"),
        (Documents, "*.pdf; *.doc; *.docx; *.xls; *.xlsx; *.ppt; *.pptx; *.odt; *.ods; *.odp; *.rtf; *.txt; *.md; *.csv"),
        (Pictures, "*.png; *.jpg; *.jpeg; *.gif; *.webp; *.bmp; *.svg; *.heic; *.tif; *.tiff; *.ico"),
        (Media, "*.mp4; *.mkv; *.mov; *.avi; *.webm; *.mp3; *.wav; *.flac; *.m4a; *.ogg"),
        (Archives, "*.zip; *.7z; *.rar; *.tar; *.gz; *.iso"),
    };

    public static string Classify(string fileName, bool isDirectory)
    {
        if (isDirectory) return Folders;
        foreach (var (category, patterns) in ByExtension)
            if (Glob.IsMatch(fileName, patterns)) return category;
        return Other;
    }

    /// <summary>Glob patterns for a "keep it tidy" rule, or null when the category can't be matched by name.</summary>
    public static string? RulePatterns(string category) =>
        ByExtension.FirstOrDefault(c => c.Category == category).Patterns;
}

public static class ItemSorter
{
    public static IEnumerable<DrawerItem> Sort(IEnumerable<DrawerItem> items, SortMode mode) => mode switch
    {
        SortMode.Name => items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase),
        SortMode.Kind => items.OrderBy(i => i.Kind).ThenBy(i => Path.GetExtension(i.Target), StringComparer.OrdinalIgnoreCase)
                              .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase),
        SortMode.MostUsed => items.OrderByDescending(i => i.LaunchCount).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase),
        _ => items,
    };
}

public static class UrlHelper
{
    public static bool TryNormalize(string input, out Uri uri)
    {
        input = input.Trim();
        if (!input.Contains("://", StringComparison.Ordinal)) input = "https://" + input;
        return Uri.TryCreate(input, UriKind.Absolute, out uri!)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
               && uri.Host.Contains('.');
    }

    static readonly Regex LinkTag = new(@"<link\b[^>]*>", RegexOptions.IgnoreCase);
    static readonly Regex Attr = new(@"(\w[\w-]*)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase);
    static readonly Regex TitleTag = new(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);

    /// <summary>Icon candidates from page HTML, best first (largest apple-touch/icon, then /favicon.ico).</summary>
    public static IReadOnlyList<Uri> IconCandidates(string html, Uri page)
    {
        var found = new List<(Uri Uri, int Score)>();
        foreach (Match tag in LinkTag.Matches(html))
        {
            var attrs = Attr.Matches(tag.Value).ToDictionary(
                m => m.Groups[1].Value.ToLowerInvariant(),
                m => m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value,
                StringComparer.OrdinalIgnoreCase);
            if (!attrs.TryGetValue("rel", out var rel) || !attrs.TryGetValue("href", out var href)) continue;
            rel = rel.ToLowerInvariant();
            if (!rel.Contains("icon")) continue;
            if (href.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || rel.Contains("mask-icon")) continue; // WPF cannot decode SVG
            if (!Uri.TryCreate(page, System.Net.WebUtility.HtmlDecode(href), out var abs)) continue;
            int size = 16;
            if (attrs.TryGetValue("sizes", out var sizes))
            {
                var first = sizes.Split(' ', 'x', 'X').FirstOrDefault();
                if (int.TryParse(first, out var s)) size = s;
            }
            if (rel.Contains("apple-touch-icon")) size = Math.Max(size, 180);
            found.Add((abs, size));
        }
        var result = found.OrderByDescending(f => f.Score).Select(f => f.Uri).Distinct().ToList();
        result.Add(new Uri(page, "/favicon.ico"));
        return result;
    }

    public static string? Title(string html)
    {
        var m = TitleTag.Match(html);
        if (!m.Success) return null;
        var t = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
        t = Regex.Replace(t, @"\s+", " ");
        return t.Length == 0 ? null : t;
    }

    /// <summary>Friendly fallback name: "www.github.com" → "Github".</summary>
    public static string NameFromHost(Uri uri)
    {
        var host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        var first = host.Split('.')[0];
        return first.Length == 0 ? host : char.ToUpperInvariant(first[0]) + first[1..];
    }
}
