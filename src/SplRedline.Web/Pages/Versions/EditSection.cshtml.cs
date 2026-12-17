using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SplRedline.Core.Data;
using SplRedline.Core.Workflow;

namespace SplRedline.Web.Pages;

[Authorize]
public class EditSectionModel(LabelReadStore store, WorkflowStore workflow) : PageModel
{
    public VersionHeader Header { get; private set; } = null!;
    public StoredSection Section { get; private set; } = null!;
    public string? Error { get; private set; }

    [BindProperty] public string ContentXml { get; set; } = "";
    [BindProperty] public string ExpectedHash { get; set; } = "";

    public async Task<IActionResult> OnGetAsync(int id, int sectionId, CancellationToken ct)
    {
        if (!await LoadAsync(id, sectionId, ct)) return NotFound();
        ContentXml = Section.ContentXml;
        ExpectedHash = (await workflow.GetAsync(id, ct))!.Header.CurrentHash;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id, int sectionId, CancellationToken ct)
    {
        try
        {
            await workflow.UpdateSectionAsync(id, sectionId, ContentXml, ExpectedHash, User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct);
            return Redirect($"/versions/{id}#s{sectionId}");
        }
        catch (WorkflowException ex)
        {
            if (!await LoadAsync(id, sectionId, ct)) return NotFound();
            Error = ex.Message;
            Response.StatusCode = ex.Status;
            return Page();
        }
    }

    async Task<bool> LoadAsync(int id, int sectionId, CancellationToken ct)
    {
        if (await store.GetVersionAsync(id, ct) is not { } version || version.Sections.FirstOrDefault(s => s.LabelSectionId == sectionId) is not { } section)
            return false;
        Header = version.Header;
        Section = section;
        return true;
    }
}
