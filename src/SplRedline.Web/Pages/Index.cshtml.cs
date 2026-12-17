using SplRedline.Core.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SplRedline.Web.Pages;

public class IndexModel(LabelReadStore store) : PageModel
{
    public IReadOnlyList<ProductSummary> Products { get; private set; } = [];
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }

    // shortcut: filters the full list in memory, fine for hundreds of products; move into the proc past a few thousand
    public async Task OnGetAsync(CancellationToken ct)
    {
        var all = await store.ListProductsAsync(ct);
        var q = Q?.Trim();
        Products = string.IsNullOrEmpty(q) ? all
            : [.. all.Where(p => p.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || (p.Labeler?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))];
    }
}
