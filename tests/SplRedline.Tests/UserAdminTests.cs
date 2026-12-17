using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using SplRedline.Core.Auth;
using SplRedline.Core.Workflow;

namespace SplRedline.Tests;

public class UserAdminTests(SqlServerFixture sql) : IClassFixture<SqlServerFixture>, IDisposable
{
    static readonly string Password = $"Aa1-{Guid.NewGuid():N}";
    readonly ServiceProvider _sp = Services(sql.AppCs);
    UserAdminStore Admin => new(sql.AppCs);
    UserManager<AppUser> Users => _sp.GetRequiredService<UserManager<AppUser>>();
    SignInManager<AppUser> SignIn => _sp.GetRequiredService<SignInManager<AppUser>>();

    static ServiceProvider Services(string appCs)
    {
        var s = new ServiceCollection();
        s.AddLogging();
        s.AddAuthentication();
        s.AddSplRedlineIdentity(appCs).AddSignInManager();
        return s.BuildServiceProvider();
    }

    async Task<AppUser> NewUser(params string[] roles)
    {
        var user = new AppUser { UserName = $"a{Guid.NewGuid():N}"[..16], DisplayName = "Admin Test" };
        Assert.True((await Users.CreateAsync(user, Password)).Succeeded);
        foreach (var r in roles)
            Assert.True((await Users.AddToRoleAsync(user, r)).Succeeded);
        return user;
    }

    static async Task<int> Status(Func<Task> act) => (await Assert.ThrowsAsync<WorkflowException>(act)).Status;

    [Fact]
    public async Task Only_admins_manage_users_and_cannot_lock_themselves_out()
    {
        var (admin, author, target) = (await NewUser(Roles.Admin), await NewUser(Roles.Author), await NewUser(Roles.Author));

        Assert.Equal(403, await Status(() => Admin.ListAsync(author.UserId)));
        Assert.Equal(403, await Status(() => Admin.SetRoleAsync(author.UserId, author.UserId, Roles.Admin, grant: true)));
        Assert.Equal(404, await Status(() => Admin.SetActiveAsync(admin.UserId, Guid.NewGuid().ToString(), false)));
        Assert.Equal(422, await Status(() => Admin.SetRoleAsync(admin.UserId, target.UserId, "Superuser", grant: true)));
        Assert.Equal(409, await Status(() => Admin.SetRoleAsync(admin.UserId, admin.UserId, Roles.Admin, grant: false)));
        Assert.Equal(409, await Status(() => Admin.SetActiveAsync(admin.UserId, admin.UserId, false)));

        var row = (await Admin.ListAsync(admin.UserId)).Single(u => u.UserId == target.UserId);
        Assert.Equal([Roles.Author], row.RoleList);
        Assert.True(row.IsActive);
    }

    [Fact]
    public async Task Role_changes_are_audited_under_the_admin_and_end_the_old_session_stamp()
    {
        var (admin, target) = (await NewUser(Roles.Admin), await NewUser(Roles.Author));
        var stamp = target.SecurityStamp;

        await Admin.SetRoleAsync(admin.UserId, target.UserId, Roles.Reviewer, grant: true);
        await Admin.SetRoleAsync(admin.UserId, target.UserId, Roles.Reviewer, grant: true); // repeat is a no-op
        await Admin.SetRoleAsync(admin.UserId, target.UserId, Roles.Author, grant: false);

        var reloaded = (await Users.FindByIdAsync(target.UserId))!;
        Assert.Equal([Roles.Reviewer], await Users.GetRolesAsync(reloaded));
        Assert.NotEqual(stamp, reloaded.SecurityStamp);
        Assert.Equal([("RoleGranted", admin.UserId), ("RoleRevoked", admin.UserId)], await Audit(target.UserName));
    }

    [Fact]
    public async Task Deactivated_users_cannot_be_found_or_hold_roles_until_reactivated()
    {
        var (admin, target) = (await NewUser(Roles.Admin), await NewUser(Roles.QAApprover));

        await Admin.SetActiveAsync(admin.UserId, target.UserId, false);
        Assert.Null(await Users.FindByNameAsync(target.UserName));
        Assert.Null(await Users.FindByIdAsync(target.UserId));
        Assert.Equal(403, await Status(() => new WorkflowStore(sql.AppCs).ListAuditAsync(target.UserId, null, 10)));
        Assert.False((await Admin.ListAsync(admin.UserId)).Single(u => u.UserId == target.UserId).IsActive);

        await Admin.SetActiveAsync(admin.UserId, target.UserId, true);
        var back = (await Users.FindByNameAsync(target.UserName))!;
        Assert.True((await SignIn.CheckPasswordSignInAsync(back, Password, lockoutOnFailure: true)).Succeeded);
        Assert.Equal([("UserDeactivated", admin.UserId), ("UserReactivated", admin.UserId)], await Audit(target.UserName));
    }

    [Fact]
    public async Task Admin_unlocks_an_account_locked_by_failed_passwords()
    {
        var (admin, target) = (await NewUser(Roles.Admin), await NewUser(Roles.Reviewer));
        for (var i = 0; i < 5; i++)
            await SignIn.CheckPasswordSignInAsync((await Users.FindByIdAsync(target.UserId))!, "wrong", lockoutOnFailure: true);
        Assert.True(await Users.IsLockedOutAsync((await Users.FindByIdAsync(target.UserId))!));
        Assert.True((await Admin.ListAsync(admin.UserId)).Single(u => u.UserId == target.UserId).IsLockedOut(DateTimeOffset.UtcNow));

        await Admin.UnlockAsync(admin.UserId, target.UserId);
        var unlocked = (await Users.FindByIdAsync(target.UserId))!;
        Assert.False(await Users.IsLockedOutAsync(unlocked));
        Assert.True((await SignIn.CheckPasswordSignInAsync(unlocked, Password, lockoutOnFailure: true)).Succeeded);
        Assert.Equal([("UserUnlocked", admin.UserId)], await Audit(target.UserName));
    }

    async Task<List<(string, string)>> Audit(string userName)
    {
        await using var db = new SqlConnection(sql.AdminCs);
        return (await db.QueryAsync<(string, string)>(
            "SELECT Action, UserId FROM dbo.AuditEvent WHERE EntityType = 'User' AND Action <> 'Created' AND Detail LIKE '%' + @userName ORDER BY AuditEventId",
            new { userName })).ToList();
    }

    public void Dispose() => _sp.Dispose();
}
