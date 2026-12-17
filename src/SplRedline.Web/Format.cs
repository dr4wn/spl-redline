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

    public static string Role(string role) => role == "QAApprover" ? "QA Approver" : role;

    public const string ThemeCookie = "splredline.theme";

    // null means follow the system setting
    public static string? Theme(string? cookie) => cookie is "light" or "dark" ? cookie : null;
}
