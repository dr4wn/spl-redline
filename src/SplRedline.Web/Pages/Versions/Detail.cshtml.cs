using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SplRedline.Core.Auth;
using SplRedline.Core.Data;
using SplRedline.Core.Diff;
using SplRedline.Core.Evidence;
using SplRedline.Core.Workflow;

namespace SplRedline.Web.Pages;

// get is public; every post re-checks sign-in here and role, status and hash in the proc
public class VersionDetailModel(LabelReadStore store, WorkflowStore workflow, EvidenceStore evidence, Signing signing) : PageModel
{
    public VersionDetail Version { get; private set; } = null!;
    public WorkflowInfo Workflow { get; private set; } = null!;
    public ILookup<int?, StoredSection> Children { get; private set; } = null!;
    public string? Error { get; private set; }

    // gist of a change against the version it was based on; null for imported versions
    public LabelDiffResult? Diff { get; private set; }
    public IReadOnlyList<SectionDiff> Changes { get; private set; } = [];
    // changed sections present in this version, in reading order, for previous and next links
    public IReadOnlyList<int> ChangedInOrder { get; private set; } = [];
    public IReadOnlyDictionary<int, SectionDiff> ChangedById { get; private set; } = new Dictionary<int, SectionDiff>();
    [TempData] public string? Done { get; set; }

    [BindProperty] public string? Password { get; set; }
    [BindProperty] public string? Reason { get; set; }
    [BindProperty] public string? ExpectedHash { get; set; }
    [BindProperty] public DateOnly? EffectiveDate { get; set; }

    public string? UserId => User.FindFirstValue(ClaimTypes.NameIdentifier);
    public bool IsAuthor => UserId is not null && UserId == Workflow.Header.CreatedBy;
    public bool Can(string role) => User.IsInRole(role);

    // mirrors the proc's round rule: only signatures after the latest Authored one count
    public bool SignedThisRound =>
        Workflow.Signatures.LastOrDefault(s => s.Meaning == "Authored") is { } round
        && Workflow.Signatures.Any(s => s.SignatureId > round.SignatureId && s.Meaning == "Reviewed" && s.UserId == UserId);

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken ct) =>
        await LoadAsync(id, ct) ? Page() : NotFound();

    public async Task<IActionResult> OnGetEvidenceAsync(int id, CancellationToken ct)
    {
        if (UserId is not { } user) return Challenge();
        try
        {
            var document = await evidence.GetAsync(id, user, ct);
            Response.Headers.CacheControl = "no-store";
            return File(EvidenceArchive.Create(document), "application/zip", $"spl-redline-change-{id}-evidence.zip");
        }
        catch (WorkflowException ex)
        {
            return StatusCode(ex.Status, ex.Message);
        }
    }

    public Task<IActionResult> OnPostSubmitAsync(int id, CancellationToken ct) =>
        Sign(id, "Submitted for review.", (user, hash) => workflow.SubmitAsync(id, user, hash, ct), ct);

    public Task<IActionResult> OnPostReviewAsync(int id, CancellationToken ct) =>
        Sign(id, "Review signed.", (user, hash) => workflow.SignReviewAsync(id, user, hash, ct), ct);

    public Task<IActionResult> OnPostApproveAsync(int id, CancellationToken ct) =>
        Sign(id, "Approved.", (user, hash) => workflow.ApproveAsync(id, user, hash, ct), ct);

    public Task<IActionResult> OnPostSendBackAsync(int id, CancellationToken ct) =>
        Act(id, "Sent back to the author.", user => workflow.SendBackAsync(id, user, Reason ?? "", ct), ct);

    public Task<IActionResult> OnPostRejectAsync(int id, CancellationToken ct) =>
        Act(id, "Change closed.", user => workflow.RejectAsync(id, user, Reason ?? "", ct), ct);

    public Task<IActionResult> OnPostEffectiveAsync(int id, CancellationToken ct) =>
        Act(id, "Now Effective.", user => workflow.MakeEffectiveAsync(id, user, EffectiveDate, ct), ct);

    Task<IActionResult> Sign(int id, string done, Func<string, string, Task> action, CancellationToken ct) =>
        Act(id, done, async _ =>
        {
            // password is checked before the proc so a wrong one never reaches the ledger
            var signer = await signing.VerifyAsync(User, Password)
                ?? throw new WorkflowException(403, "Password did not match. Five failures lock the account for 15 minutes.");
            await action(signer, ExpectedHash ?? "");
        }, ct);

    async Task<IActionResult> Act(int id, string done, Func<string, Task> action, CancellationToken ct)
    {
        if (UserId is not { } user) return Challenge();
        try
        {
            await action(user);
            Done = done;
            return RedirectToPage(new { id });
        }
        catch (WorkflowException ex)
        {
            if (!await LoadAsync(id, ct)) return NotFound();
            Error = ex.Message;
            Password = null;
            Response.StatusCode = ex.Status;
            return Page();
        }
    }

    async Task<bool> LoadAsync(int id, CancellationToken ct)
    {
        if (await store.GetVersionAsync(id, ct) is not { } version || await workflow.GetAsync(id, ct) is not { } info)
            return false;
        Version = version;
        Workflow = info;
        Children = version.Sections.ToLookup(s => s.ParentSectionId);

        if (info.Header.BasedOnVersionId is int baseId && await store.GetVersionAsync(baseId, ct) is { } baseVersion)
        {
            Diff = LabelDiff.Compare(baseVersion.Sections, version.Sections);
            Changes = Diff.Sections.Where(s => s.Kind != ChangeKind.Unchanged).ToList();
            ChangedById = Changes.Where(s => s.New is not null).ToDictionary(s => s.New!.LabelSectionId);
            ChangedInOrder = ReadingOrder(null).Where(ChangedById.ContainsKey).ToList();
        }
        return true;
    }

    // same walk as the page body, so previous and next follow what the reader sees
    IEnumerable<int> ReadingOrder(int? parentId) =>
        Children[parentId].SelectMany(s => ReadingOrder(s.LabelSectionId).Prepend(s.LabelSectionId));
}
