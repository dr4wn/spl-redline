namespace SplRedline.Web;

public static class Format
{
    // imported versions carry the SPL number; changes authored here do not have one
    public static string Version(int? splVersion, int labelVersionId) =>
        splVersion is int n ? $"v{n}" : $"change {labelVersionId}";

    public static string Status(string status) => status == "InReview" ? "In review" : status;

    public static string StatusClass(string status) => $"badge s-{status.ToLowerInvariant()}";
}
