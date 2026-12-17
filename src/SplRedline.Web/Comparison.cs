using SplRedline.Core.Data;
using SplRedline.Core.Diff;

namespace SplRedline.Web;

public sealed record Comparison(VersionHeader From, VersionHeader To, LabelDiffResult Diff)
{
    public bool HashesMatch => From.ContentHash == To.ContentHash;

    public enum Error { None, NotFound, DifferentProducts }

    public static async Task<(Comparison?, Error)> LoadAsync(LabelReadStore store, int from, int to, CancellationToken ct)
    {
        var a = await store.GetVersionAsync(from, ct);
        var b = await store.GetVersionAsync(to, ct);
        if (a is null || b is null) return (null, Error.NotFound);
        if (a.Header.SetId != b.Header.SetId) return (null, Error.DifferentProducts);
        return (new Comparison(a.Header, b.Header, LabelDiff.Compare(a.Sections, b.Sections)), Error.None);
    }
}
