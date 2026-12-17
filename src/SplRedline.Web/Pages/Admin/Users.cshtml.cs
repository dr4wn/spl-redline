using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SplRedline.Core.Auth;
using SplRedline.Core.Workflow;

namespace SplRedline.Web.Pages.Admin;

// the procs re-check Admin on every call; this attribute only keeps others off the page
[Authorize(Roles = Roles.Admin)]
public class UsersModel(UserAdminStore admin, UserManager<AppUser> users, SignInManager<AppUser> signIn) : PageModel
{
    public IReadOnlyList<UserRow> Users { get; private set; } = [];
    public string? Error { get; private set; }
    [TempData] public string? Done { get; set; }

    [BindProperty, Required, StringLength(64, MinimumLength = 2), RegularExpression("^[a-zA-Z0-9._-]+$", ErrorMessage = "Letters, digits, dot, dash or underscore.")]
    [Display(Name = "User name")]
    public string? NewUserName { get; set; }

    [BindProperty, Required, StringLength(256), Display(Name = "Display name")]
    public string? NewDisplayName { get; set; }

    [BindProperty, Required, DataType(DataType.Password), StringLength(256, MinimumLength = 12), Display(Name = "Initial password")]
    public string? NewPassword { get; set; }

    [BindProperty] public List<string> NewRoles { get; set; } = [];

    public string Me => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public Task OnGetAsync(CancellationToken ct) => LoadAsync(ct);

    public async Task<IActionResult> OnPostCreateAsync(CancellationToken ct)
    {
        if (!ModelState.IsValid || NewRoles.Any(r => !Roles.All.Contains(r)))
            return await Fail("Check the new user's fields.", 422, ct);

        var user = new AppUser { UserName = NewUserName!, DisplayName = NewDisplayName!.Trim() };
        var created = await users.CreateAsync(user, NewPassword!);
        if (!created.Succeeded)
            return await Fail(string.Join(" ", created.Errors.Select(e => e.Description)), 422, ct);
        return await Act($"Created {user.UserName}.", async () =>
        {
            foreach (var role in NewRoles.Distinct())
                await admin.SetRoleAsync(Me, user.UserId, role, grant: true, ct);
        }, ct);
    }

    public Task<IActionResult> OnPostRoleAsync(string userId, string role, bool grant, CancellationToken ct) =>
        Act(grant ? $"Granted {role}." : $"Revoked {role}.", async () =>
        {
            await admin.SetRoleAsync(Me, userId, role, grant, ct);
            // the proc rotates the stamp, which would sign out the admin's own session at the next check
            if (userId == Me && await users.FindByIdAsync(Me) is { } self)
                await signIn.RefreshSignInAsync(self);
        }, ct);

    public Task<IActionResult> OnPostActiveAsync(string userId, bool active, CancellationToken ct) =>
        Act(active ? "Account reactivated." : "Account deactivated; open sessions end within a minute.",
            () => admin.SetActiveAsync(Me, userId, active, ct), ct);

    public Task<IActionResult> OnPostUnlockAsync(string userId, CancellationToken ct) =>
        Act("Account unlocked.", () => admin.UnlockAsync(Me, userId, ct), ct);

    async Task<IActionResult> Act(string done, Func<Task> action, CancellationToken ct)
    {
        try
        {
            await action();
            Done = done;
            return RedirectToPage();
        }
        catch (WorkflowException ex)
        {
            return await Fail(ex.Message, ex.Status, ct);
        }
    }

    async Task<IActionResult> Fail(string message, int status, CancellationToken ct)
    {
        Error = message;
        NewPassword = null;
        Response.StatusCode = status;
        await LoadAsync(ct);
        return Page();
    }

    async Task LoadAsync(CancellationToken ct) => Users = await admin.ListAsync(Me, ct);
}
