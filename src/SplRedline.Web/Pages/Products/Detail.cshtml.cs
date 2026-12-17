using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SplRedline.Core.Data;
using SplRedline.Core.Workflow;

namespace SplRedline.Web.Pages;

public class ProductDetailModel(LabelReadStore store, WorkflowStore workflow) : PageModel
{
    static readonly string[] OpenStatuses = ["Draft", "InReview", "Approved"];

    public ProductDetail Product { get; private set; } = null!;
    public IReadOnlyList<VersionSummary> Versions { get; private set; } = [];
    public VersionSummary? OpenChange => Versions.FirstOrDefault(v => OpenStatuses.Contains(v.Status));
    public bool HasEffective => Versions.Any(v => v.Status == "Effective");
    public string? Error { get; private set; }

    [BindProperty] public string? ChangeTitle { get; set; }
    [BindProperty] public string? Justification { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid setId, CancellationToken ct) =>
        await LoadAsync(setId, ct) ? Page() : NotFound();

    public async Task<IActionResult> OnPostStartAsync(Guid setId, CancellationToken ct)
    {
        if (User.FindFirstValue(ClaimTypes.NameIdentifier) is not { } user) return Challenge();
        try
        {
            var id = await workflow.CreateDraftAsync(setId, user, ChangeTitle ?? "", Justification ?? "", ct);
            return Redirect($"/versions/{id}");
        }
        catch (WorkflowException ex)
        {
            if (!await LoadAsync(setId, ct)) return NotFound();
            Error = ex.Message;
            Response.StatusCode = ex.Status;
            return Page();
        }
    }

    async Task<bool> LoadAsync(Guid setId, CancellationToken ct)
    {
        if (await store.GetProductAsync(setId, ct) is not { } product) return false;
        Product = product;
        Versions = await store.ListVersionsAsync(setId, ct) ?? [];
        return true;
    }
}
