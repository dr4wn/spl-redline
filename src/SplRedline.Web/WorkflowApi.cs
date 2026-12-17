using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using SplRedline.Core.Auth;
using SplRedline.Core.Workflow;

namespace SplRedline.Web;

// change control over JSON, same procs and rules as the pages.
// csrf: writes take a JSON body, so a cross-site form gets 415 and a cross-site fetch needs a CORS preflight
// that this app never grants; the auth cookie is SameSite=Strict on top of that.
public static class WorkflowApi
{
    public sealed record SessionRequest(string UserName, string Password);
    public sealed record SessionResponse(string UserId, string DisplayName, IReadOnlyList<string> Roles);
    public sealed record ChangeRequest(string Title, string Justification);
    public sealed record SectionEdit(string ContentXml, string ExpectedHash);
    public sealed record SectionSaved(string ContentHash);
    public sealed record SignRequest(string Password, string ExpectedHash);
    public sealed record ReasonRequest(string Reason);
    public sealed record EffectiveRequest(DateOnly? EffectiveDate);

    public static void MapWorkflowApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").WithTags("Change control");

        api.MapPost("/session", async (SessionRequest body, SignInManager<AppUser> signIn, UserManager<AppUser> users) =>
        {
            var result = await signIn.PasswordSignInAsync(body.UserName, body.Password, isPersistent: false, lockoutOnFailure: true);
            if (!result.Succeeded)
                return Results.Problem(result.IsLockedOut ? "Account locked for 15 minutes after 5 failures." : "Sign-in failed.",
                    statusCode: StatusCodes.Status401Unauthorized);
            var user = (await users.FindByNameAsync(body.UserName))!;
            return Results.Ok(new SessionResponse(user.UserId, user.DisplayName, [.. await users.GetRolesAsync(user)]));
        });

        api.MapDelete("/session", async (SignInManager<AppUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return Results.NoContent();
        }).RequireAuthorization();

        api.MapGet("/versions/{id:int}/workflow", async (int id, WorkflowStore workflow, CancellationToken ct) =>
            await workflow.GetAsync(id, ct) is { } info ? Results.Ok(info) : Results.NotFound());

        var write = api.MapGroup("").RequireAuthorization();

        write.MapPost("/products/{setId:guid}/changes", (Guid setId, ChangeRequest body, ClaimsPrincipal user, WorkflowStore workflow, CancellationToken ct) =>
            Run(async () =>
            {
                var id = await workflow.CreateDraftAsync(setId, UserId(user), body.Title, body.Justification, ct);
                return Results.Created($"/api/v1/versions/{id}", await workflow.GetAsync(id, ct));
            }));

        write.MapPut("/versions/{id:int}/sections/{sectionId:int}", (int id, int sectionId, SectionEdit body, ClaimsPrincipal user,
                WorkflowStore workflow, CancellationToken ct) =>
            Run(async () => Results.Ok(new SectionSaved(
                await workflow.UpdateSectionAsync(id, sectionId, body.ContentXml, body.ExpectedHash, UserId(user), ct)))));

        MapSign(write, "submit", (w, id, u, hash, ct) => w.SubmitAsync(id, u, hash, ct));
        MapSign(write, "review", (w, id, u, hash, ct) => w.SignReviewAsync(id, u, hash, ct));
        MapSign(write, "approve", (w, id, u, hash, ct) => w.ApproveAsync(id, u, hash, ct));

        MapReason(write, "send-back", (w, id, u, reason, ct) => w.SendBackAsync(id, u, reason, ct));
        MapReason(write, "reject", (w, id, u, reason, ct) => w.RejectAsync(id, u, reason, ct));

        write.MapPost("/versions/{id:int}/effective", (int id, EffectiveRequest body, ClaimsPrincipal user, WorkflowStore workflow, CancellationToken ct) =>
            Run(() => Done(workflow, id, workflow.MakeEffectiveAsync(id, UserId(user), body.EffectiveDate, ct), ct)));

        // newest first; page with before=<auditEventId of the last row>
        write.MapGet("/audit", (long? before, int? take, ClaimsPrincipal user, WorkflowStore workflow, CancellationToken ct) =>
            Run(async () => Results.Ok(await workflow.ListAuditAsync(UserId(user), before, Math.Clamp(take ?? 100, 1, 500), ct))));
    }

    // signature ceremony: password re-entered on every signature, failures count toward lockout
    static void MapSign(RouteGroupBuilder write, string action, Func<WorkflowStore, int, string, string, CancellationToken, Task> sign) =>
        write.MapPost($"/versions/{{id:int}}/{action}", (int id, SignRequest body, ClaimsPrincipal user, Signing signing,
                WorkflowStore workflow, CancellationToken ct) =>
            Run(async () =>
            {
                var signer = await signing.VerifyAsync(user, body.Password)
                    ?? throw new WorkflowException(403, "Password did not match. Five failures lock the account for 15 minutes.");
                return await Done(workflow, id, sign(workflow, id, signer, body.ExpectedHash, ct), ct);
            }));

    static void MapReason(RouteGroupBuilder write, string action, Func<WorkflowStore, int, string, string, CancellationToken, Task> act) =>
        write.MapPost($"/versions/{{id:int}}/{action}", (int id, ReasonRequest body, ClaimsPrincipal user, WorkflowStore workflow, CancellationToken ct) =>
            Run(() => Done(workflow, id, act(workflow, id, UserId(user), body.Reason, ct), ct)));

    static async Task<IResult> Done(WorkflowStore workflow, int id, Task action, CancellationToken ct)
    {
        await action;
        return Results.Ok(await workflow.GetAsync(id, ct));
    }

    static async Task<IResult> Run(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (WorkflowException ex) { return Results.Problem(ex.Message, statusCode: ex.Status); }
    }

    static string UserId(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier)!;
}
