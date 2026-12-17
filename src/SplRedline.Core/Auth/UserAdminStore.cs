using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using SplRedline.Core.Workflow;

namespace SplRedline.Core.Auth;

public sealed record UserRow(string UserId, string UserName, string DisplayName, bool IsActive, DateTimeOffset? LockoutEnd,
    DateTime CreatedUtc, string Roles, bool IsSynthetic)
{
    public IReadOnlyList<string> RoleList => Roles.Length == 0 ? [] : Roles.Split(',');
    public bool IsLockedOut(DateTimeOffset now) => LockoutEnd > now;
}

// admin-only user changes; each proc checks the acting user is an Admin and audits under that user
public sealed class UserAdminStore(string connectionString)
{
    public Task<IReadOnlyList<UserRow>> ListAsync(string actingUserId, CancellationToken ct = default) =>
        Run<IReadOnlyList<UserRow>>(async db => (await db.QueryAsync<UserRow>(Proc("dbo.usp_Admin_User_List", new { ActingUserId = actingUserId }, ct))).ToList());

    public Task SetRoleAsync(string actingUserId, string userId, string role, bool grant, CancellationToken ct = default) =>
        Run(db => db.ExecuteAsync(Proc("dbo.usp_Admin_User_SetRole", new { ActingUserId = actingUserId, UserId = userId, RoleName = role, Grant = grant }, ct)));

    public Task SetActiveAsync(string actingUserId, string userId, bool active, CancellationToken ct = default) =>
        Run(db => db.ExecuteAsync(Proc("dbo.usp_Admin_User_SetActive", new { ActingUserId = actingUserId, UserId = userId, IsActive = active }, ct)));

    public Task UnlockAsync(string actingUserId, string userId, CancellationToken ct = default) =>
        Run(db => db.ExecuteAsync(Proc("dbo.usp_Admin_User_Unlock", new { ActingUserId = actingUserId, UserId = userId }, ct)));

    async Task<T> Run<T>(Func<SqlConnection, Task<T>> action)
    {
        await using var db = new SqlConnection(connectionString);
        try { return await action(db); }
        catch (SqlException ex) when (WorkflowException.IsRule(ex)) { throw WorkflowException.FromRule(ex); }
    }

    static CommandDefinition Proc(string name, object args, CancellationToken ct) =>
        new(name, args, commandType: CommandType.StoredProcedure, cancellationToken: ct);
}
