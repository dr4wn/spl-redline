using System.Text.RegularExpressions;

namespace SplRedline.Web;

public static class Format
{
    // imported versions carry the SPL number; changes authored here do not have one
    public static string Version(int? splVersion, int labelVersionId) =>
        splVersion is int n ? $"v{n}" : $"change {labelVersionId}";

    public static string Status(string status) => status == "InReview" ? "In review" : status;

    public static string StatusClass(string status) => $"badge s-{status.ToLowerInvariant()}";

    // avatar placeholder until users have photos: first letters of the first and last word
    public static string Initials(string? displayName)
    {
        var words = (displayName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length switch
        {
            0 => "?",
            1 => char.ToUpperInvariant(words[0][0]).ToString(),
            _ => $"{char.ToUpperInvariant(words[0][0])}{char.ToUpperInvariant(words[^1][0])}",
        };
    }

    // dailymed titles are upper case, list every product in the set and end with the labeler in brackets:
    // "KEYTRUDA (PEMBROLIZUMAB) INJECTION, SOLUTION KEYTRUDA (...) ... [MERCK SHARP & DOHME LLC ]"
    // display drops the labeler (it has its own field), puts each product on its own clause and uses sentence case
    // shortcut: brands with inner capitals (SoloStar) come out lower case; the stored title stays as imported
    public static string ProductName(string title)
    {
        var t = Regex.Replace(title, @"\s*\[[^\[\]]*\]\s*$", "").Trim();
        var brand = Regex.Match(t, @"^[\w-]+").Value;
        if (brand.Length == 0) return t;

        // a new product starts wherever the brand recurs outside parentheses
        var starts = new List<int> { 0 };
        foreach (Match m in Regex.Matches(t, $@"\b{Regex.Escape(brand)}\b", RegexOptions.IgnoreCase))
            if (m.Index > 0 && t[..m.Index].Count(c => c == '(') == t[..m.Index].Count(c => c == ')'))
                starts.Add(m.Index);
        starts.Add(t.Length);

        var products = Enumerable.Range(0, starts.Count - 1)
            .Select(i => SentenceCase(t[starts[i]..starts[i + 1]].Trim()))
            .Distinct();
        return string.Join("; ", products);
    }

    static readonly HashSet<string> Acronyms = ["usp", "hcl", "er", "xr", "xl", "sr", "dr", "cr", "odt", "hfa", "iv"];

    static string SentenceCase(string s)
    {
        s = Regex.Replace(s.ToLowerInvariant(), @"\b[a-z]+\b", m => Acronyms.Contains(m.Value) ? m.Value.ToUpperInvariant() : m.Value);
        return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    }

    public static string Role(string role) => role == "QAApprover" ? "QA Approver" : role;

    public const string ThemeCookie = "splredline.theme";

    // null means follow the system setting
    public static string? Theme(string? cookie) => cookie is "light" or "dark" ? cookie : null;
}
