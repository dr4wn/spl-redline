using SplRedline.Core.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SplRedline.Web.Pages;

public class VersionDetailModel(LabelReadStore store) : PageModel
{
    public VersionDetail Version { get; private set; } = null!;
    public ILookup<int?, StoredSection> Children { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken ct)
    {
        if (await store.GetVersionAsync(id, ct) is not { } version) return NotFound();
        Version = version;
        Children = version.Sections.ToLookup(s => s.ParentSectionId);
        return Page();
    }
}
