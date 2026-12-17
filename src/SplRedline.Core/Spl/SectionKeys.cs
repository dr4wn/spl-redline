using System.Text.RegularExpressions;

namespace SplRedline.Core.Spl;

// section ids change every version, so sections are matched across versions by this key
public static partial class SectionKeys
{
    // coded sections key on their LOINC code, unclassified ones on parent key plus normalized title
    public static string Build(string loincCode, string title, string? parentKey)
    {
        if (loincCode != SplParser.UnclassifiedCode)
            return loincCode;
        var t = NormalizeTitle(title);
        // cap keeps nested keys inside the 400 char column
        if (t.Length > 100) t = t[..100];
        return $"{parentKey ?? "root"}/{(t.Length == 0 ? "untitled" : t)}";
    }

    // "2.1 Hypertension" and "Hypertension:" both become "hypertension"
    public static string NormalizeTitle(string title)
    {
        var t = LeadingNumber().Replace(title, "");
        t = Whitespace().Replace(t, " ").Trim().TrimEnd(':', '.').Trim();
        return t.ToLowerInvariant();
    }

    [GeneratedRegex(@"^\s*\d+(\.\d+)*\.?\s+")]
    private static partial Regex LeadingNumber();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
