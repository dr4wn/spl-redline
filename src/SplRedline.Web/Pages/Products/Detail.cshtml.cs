using SplRedline.Core.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SplRedline.Web.Pages;

public class ProductDetailModel(LabelReadStore store) : PageModel
{
    public ProductDetail Product { get; private set; } = null!;
    public IReadOnlyList<VersionSummary> Versions { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(Guid setId, CancellationToken ct)
    {
        if (await store.GetProductAsync(setId, ct) is not { } product) return NotFound();
        Product = product;
        Versions = await store.ListVersionsAsync(setId, ct) ?? [];
        return Page();
    }
}
