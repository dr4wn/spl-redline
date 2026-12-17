using SplRedline.Core.Data;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SplRedline.Web.Pages;

public class IndexModel(LabelReadStore store) : PageModel
{
    public IReadOnlyList<ProductSummary> Products { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct) => Products = await store.ListProductsAsync(ct);
}
