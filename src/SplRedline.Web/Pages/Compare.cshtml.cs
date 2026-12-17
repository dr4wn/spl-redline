using SplRedline.Core.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SplRedline.Web.Pages;

public class CompareModel(LabelReadStore store) : PageModel
{
    public Comparison Comparison { get; private set; } = null!;
    public bool ShowUnchanged { get; private set; }

    public async Task<IActionResult> OnGetAsync(int from, int to, bool all, CancellationToken ct)
    {
        var (c, error) = await Comparison.LoadAsync(store, from, to, ct);
        if (error == Comparison.Error.NotFound) return NotFound();
        if (error == Comparison.Error.DifferentProducts) return StatusCode(StatusCodes.Status422UnprocessableEntity);
        Comparison = c!;
        ShowUnchanged = all;
        return Page();
    }
}
