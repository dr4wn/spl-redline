using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SplRedline.Core.Workflow;

namespace SplRedline.Web.Pages;

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class DashboardModel(WorkflowStore workflow, IConfiguration config) : PageModel
{
    public int OverdueDays { get; } = config.GetValue("Dashboard:OverdueDays", 7);
    public DateTime Now { get; } = DateTime.UtcNow;
    public IReadOnlyList<ChangeActivity> Recent { get; private set; } = [];
    public IReadOnlyList<OpenChange> Shown { get; private set; } = [];
    public string Filter { get; private set; } = "all";
    public (string Key, string Label, int Count)[] Filters { get; private set; } = [];

    public bool Overdue(OpenChange change) => Now - change.CreatedUtc >= TimeSpan.FromDays(OverdueDays);

    public async Task OnGetAsync(string? queue, CancellationToken ct)
    {
        if (OverdueDays is < 1 or > 3650)
            throw new InvalidOperationException("Dashboard:OverdueDays must be between 1 and 3650.");
        var data = await workflow.DashboardAsync(ct);
        Recent = data.Recent;
        var reviews = data.Open.Where(c => c.Stage == "Review").ToList();
        var approvals = data.Open.Where(c => c.Stage == "Approval").ToList();
        var overdue = data.Open.Where(Overdue).ToList();
        Filters = [("all", "All open", data.Open.Count), ("reviews", "Pending reviews", reviews.Count),
            ("approvals", "Pending approvals", approvals.Count), ("overdue", "Overdue", overdue.Count)];
        Filter = queue is "reviews" or "approvals" or "overdue" ? queue : "all";
        Shown = Filter switch
        {
            "reviews" => reviews, "approvals" => approvals, "overdue" => overdue, _ => data.Open
        };
    }
}
