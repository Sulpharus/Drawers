namespace Drawers.Core;

/// <summary>
/// Duplicate rules for one drawer. Two items are the same ("straight duplicate") when they launch the same thing:
/// their identity keys match (the app layer resolves shortcuts to what they open). Different things that merely share
/// a name are a name clash, which the user is warned about.
/// </summary>
public static class Duplicates
{
    /// <summary>Canonical form of an identity: case, quotes, surrounding blanks and trailing slashes don't matter.</summary>
    public static string Canonical(string identity) => identity.Trim().Trim('"').Trim().TrimEnd('/', '\\').ToLowerInvariant();

    public static bool SameName(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Indexes of items whose key already appeared earlier in the list (the first one is the original).</summary>
    public static List<int> LaterDuplicates(IReadOnlyList<string> keys)
    {
        var seen = new HashSet<string>();
        var later = new List<int>();
        for (int i = 0; i < keys.Count; i++)
            if (!seen.Add(Canonical(keys[i]))) later.Add(i);
        return later;
    }
}
