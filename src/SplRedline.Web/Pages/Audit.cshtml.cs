using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SplRedline.Core.Auth;
using SplRedline.Core.Workflow;

namespace SplRedline.Web.Pages;

// the proc re-checks the role; this attribute only sends others to sign-in or the denied page
[Authorize(Roles = $"{Roles.Admin},{Roles.QAApprover}")]
public class AuditModel(WorkflowStore workflow) : PageModel
{
    public const int PageSize = 100;
    public IReadOnlyList<AuditRow> Events { get; private set; } = [];

    public async Task OnGetAsync(long? before, CancellationToken ct) =>
        Events = await workflow.ListAuditAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, before, PageSize, ct);
}
