using SplRedline.Core.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SplRedline.Web.Pages;

public class IndexModel(LabelReadStore store) : PageModel
{
    public IReadOnlyList<ProductSummary> Products { get; private set; } = [];
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }

    public int Shown { get; private set; }

    // every row is rendered; non-matching rows are hidden so filter.js can widen the filter without a round trip
    public async Task OnGetAsync(CancellationToken ct)
    {
        Products = await store.ListProductsAsync(ct);
        Shown = Products.Count(Matches);
    }

    public bool Matches(ProductSummary p) => Q?.Trim() is not { Length: > 0 } q || FilterText(p).Contains(q.ToLowerInvariant());

    public static string FilterText(ProductSummary p) => $"{p.Title} {p.Labeler}".ToLowerInvariant();
}
