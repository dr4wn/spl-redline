using System.Data;
using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;

namespace SplRedline.Core.Auth;

public sealed class AppUser
{
    public string UserId { get; set; } = Guid.NewGuid().ToString();
    public string UserName { get; set; } = "";
    public string NormalizedUserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? PasswordHash { get; set; }
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString();
    public string ConcurrencyStamp { get; set; } = Guid.NewGuid().ToString();
    public bool LockoutEnabled { get; set; } = true;
    public DateTimeOffset? LockoutEnd { get; set; }
    public int AccessFailedCount { get; set; }
    public bool IsActive { get; set; } = true;
    // simulator accounts; fixed at creation
    public bool IsSynthetic { get; init; }
}

public static class Roles
{
    public const string Author = "Author", Reviewer = "Reviewer", QAApprover = "QAApprover", Admin = "Admin";
    public static readonly string[] All = [Author, Reviewer, QAApprover, Admin];
}

// identity store over procs, so the app login keeps EXECUTE only
// lockout, stamp and hash setters only touch the object; UserManager persists them through UpdateAsync
public sealed class DapperUserStore(string connectionString) :
    IUserPasswordStore<AppUser>, IUserSecurityStampStore<AppUser>, IUserLockoutStore<AppUser>, IUserRoleStore<AppUser>
{
    const int Conflict = 50409;

    public async Task<IdentityResult> CreateAsync(AppUser user, CancellationToken ct)
    {
        try
        {
            await Exec("dbo.usp_User_Create", new
            {
                user.UserId, user.UserName, user.NormalizedUserName, user.DisplayName,
                user.PasswordHash, user.SecurityStamp, user.ConcurrencyStamp, user.LockoutEnabled, user.IsSynthetic,
            }, ct);
            return IdentityResult.Success;
        }
        catch (SqlException ex) when (ex.Number == Conflict)
        {
            return IdentityResult.Failed(new IdentityErrorDescriber().DuplicateUserName(user.UserName));
        }
    }

    public async Task<IdentityResult> UpdateAsync(AppUser user, CancellationToken ct)
    {
        var expected = user.ConcurrencyStamp;
        var next = Guid.NewGuid().ToString();
        try
        {
            await Exec("dbo.usp_User_Update", new
            {
                user.UserId, ExpectedConcurrencyStamp = expected, user.UserName, user.NormalizedUserName, user.DisplayName,
                user.PasswordHash, user.SecurityStamp, ConcurrencyStamp = next, user.LockoutEnabled, user.LockoutEnd, user.AccessFailedCount,
            }, ct);
            user.ConcurrencyStamp = next;
            return IdentityResult.Success;
        }
        catch (SqlException ex) when (ex.Number == Conflict)
        {
            return IdentityResult.Failed(new IdentityErrorDescriber().ConcurrencyFailure());
        }
    }

    // signatures and audit rows reference users forever, deactivate instead
    public Task<IdentityResult> DeleteAsync(AppUser user, CancellationToken ct) =>
        Task.FromResult(IdentityResult.Failed(new IdentityError { Code = "NoDelete", Description = "Users are deactivated, not deleted." }));

    public Task<AppUser?> FindByIdAsync(string userId, CancellationToken ct) =>
        One("dbo.usp_User_FindById", new { UserId = userId }, ct);

    public Task<AppUser?> FindByNameAsync(string normalizedUserName, CancellationToken ct) =>
        One("dbo.usp_User_FindByName", new { NormalizedUserName = normalizedUserName }, ct);

    public Task<string> GetUserIdAsync(AppUser user, CancellationToken ct) => Task.FromResult(user.UserId);
    public Task<string?> GetUserNameAsync(AppUser user, CancellationToken ct) => Task.FromResult<string?>(user.UserName);
    public Task SetUserNameAsync(AppUser user, string? userName, CancellationToken ct) { user.UserName = userName ?? ""; return Task.CompletedTask; }
    public Task<string?> GetNormalizedUserNameAsync(AppUser user, CancellationToken ct) => Task.FromResult<string?>(user.NormalizedUserName);
    public Task SetNormalizedUserNameAsync(AppUser user, string? name, CancellationToken ct) { user.NormalizedUserName = name ?? ""; return Task.CompletedTask; }

    public Task SetPasswordHashAsync(AppUser user, string? hash, CancellationToken ct) { user.PasswordHash = hash; return Task.CompletedTask; }
    public Task<string?> GetPasswordHashAsync(AppUser user, CancellationToken ct) => Task.FromResult(user.PasswordHash);
    public Task<bool> HasPasswordAsync(AppUser user, CancellationToken ct) => Task.FromResult(user.PasswordHash is not null);

    public Task SetSecurityStampAsync(AppUser user, string stamp, CancellationToken ct) { user.SecurityStamp = stamp; return Task.CompletedTask; }
    public Task<string?> GetSecurityStampAsync(AppUser user, CancellationToken ct) => Task.FromResult<string?>(user.SecurityStamp);

    public Task<DateTimeOffset?> GetLockoutEndDateAsync(AppUser user, CancellationToken ct) => Task.FromResult(user.LockoutEnd);
    public Task SetLockoutEndDateAsync(AppUser user, DateTimeOffset? end, CancellationToken ct) { user.LockoutEnd = end; return Task.CompletedTask; }
    public Task<int> IncrementAccessFailedCountAsync(AppUser user, CancellationToken ct) => Task.FromResult(++user.AccessFailedCount);
    public Task ResetAccessFailedCountAsync(AppUser user, CancellationToken ct) { user.AccessFailedCount = 0; return Task.CompletedTask; }
    public Task<int> GetAccessFailedCountAsync(AppUser user, CancellationToken ct) => Task.FromResult(user.AccessFailedCount);
    public Task<bool> GetLockoutEnabledAsync(AppUser user, CancellationToken ct) => Task.FromResult(user.LockoutEnabled);
    public Task SetLockoutEnabledAsync(AppUser user, bool enabled, CancellationToken ct) { user.LockoutEnabled = enabled; return Task.CompletedTask; }

    // UserManager hands roles over normalized (upper case), the table keeps canonical names
    public Task AddToRoleAsync(AppUser user, string roleName, CancellationToken ct) =>
        Exec("dbo.usp_UserRole_Add", new { user.UserId, RoleName = Canonical(roleName) }, ct);

    public Task RemoveFromRoleAsync(AppUser user, string roleName, CancellationToken ct) =>
        Exec("dbo.usp_UserRole_Remove", new { user.UserId, RoleName = Canonical(roleName) }, ct);

    public async Task<IList<string>> GetRolesAsync(AppUser user, CancellationToken ct)
    {
        await using var db = new SqlConnection(connectionString);
        return (await db.QueryAsync<string>(Proc("dbo.usp_UserRole_ListForUser", new { user.UserId }, ct))).ToList();
    }

    public async Task<bool> IsInRoleAsync(AppUser user, string roleName, CancellationToken ct) =>
        (await GetRolesAsync(user, ct)).Contains(Canonical(roleName));

    public async Task<IList<AppUser>> GetUsersInRoleAsync(string roleName, CancellationToken ct)
    {
        await using var db = new SqlConnection(connectionString);
        return (await db.QueryAsync<AppUser>(Proc("dbo.usp_UserRole_ListUsers", new { RoleName = Canonical(roleName) }, ct))).ToList();
    }

    static string Canonical(string roleName) =>
        Roles.All.FirstOrDefault(r => string.Equals(r, roleName, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"Unknown role {roleName}.", nameof(roleName));

    async Task<AppUser?> One(string proc, object args, CancellationToken ct)
    {
        await using var db = new SqlConnection(connectionString);
        var user = await db.QuerySingleOrDefaultAsync<AppUser>(Proc(proc, args, ct));
        // inactive accounts behave as missing: no sign-in, no signing
        return user is { IsActive: true } ? user : null;
    }

    async Task Exec(string proc, object args, CancellationToken ct)
    {
        await using var db = new SqlConnection(connectionString);
        await db.ExecuteAsync(Proc(proc, args, ct));
    }

    static CommandDefinition Proc(string name, object args, CancellationToken ct) =>
        new(name, args, commandType: CommandType.StoredProcedure, cancellationToken: ct);

    public void Dispose() { }
}
