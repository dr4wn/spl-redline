using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using SplRedline.Core.Auth;

namespace SplRedline.Tests;

public class AuthTests(SqlServerFixture sql) : IClassFixture<SqlServerFixture>, IDisposable
{
    static readonly string Password = $"Aa1-{Guid.NewGuid():N}";
    readonly ServiceProvider _sp = Services(sql.AppCs);

    static ServiceProvider Services(string appCs)
    {
        var s = new ServiceCollection();
        s.AddLogging();
        s.AddAuthentication();
        s.AddSplRedlineIdentity(appCs).AddSignInManager();
        return s.BuildServiceProvider();
    }

    UserManager<AppUser> Users => _sp.GetRequiredService<UserManager<AppUser>>();
    SignInManager<AppUser> SignIn => _sp.GetRequiredService<SignInManager<AppUser>>();

    async Task<AppUser> NewUser(params string[] roles)
    {
        var user = new AppUser { UserName = $"user-{Guid.NewGuid():N}"[..20], DisplayName = "Test User" };
        var created = await Users.CreateAsync(user, Password);
        Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(e => e.Description)));
        foreach (var r in roles)
            Assert.True((await Users.AddToRoleAsync(user, r)).Succeeded);
        return (await Users.FindByNameAsync(user.UserName))!;
    }

    [Fact]
    public async Task Password_sign_in_and_signing_reauth()
    {
        var user = await NewUser(Roles.Author);

        Assert.True((await SignIn.CheckPasswordSignInAsync(user, Password, lockoutOnFailure: true)).Succeeded);
        Assert.False((await SignIn.CheckPasswordSignInAsync(user, "wrong", lockoutOnFailure: true)).Succeeded);
        // signature ceremony re-checks the password on a fresh load
        Assert.True(await Users.CheckPasswordAsync((await Users.FindByIdAsync(user.UserId))!, Password));
        Assert.Equal([Roles.Author], await Users.GetRolesAsync(user));
        Assert.NotNull(user.PasswordHash);
        Assert.DoesNotContain(Password, user.PasswordHash);
    }

    [Fact]
    public async Task Principal_carries_roles_and_display_name()
    {
        var user = await NewUser(Roles.Reviewer, Roles.QAApprover);
        var principal = await SignIn.CreateUserPrincipalAsync(user);

        Assert.True(principal.IsInRole(Roles.Reviewer));
        Assert.True(principal.IsInRole(Roles.QAApprover));
        Assert.False(principal.IsInRole(Roles.Author));
        Assert.Equal("Test User", principal.FindFirst(RoleClaimsFactory.DisplayNameClaim)?.Value);
        Assert.Equal(user.UserId, Users.GetUserId(principal));
    }

    [Fact]
    public async Task Five_failures_lock_the_account_even_for_the_right_password()
    {
        var user = await NewUser();
        for (var i = 0; i < 5; i++)
            await SignIn.CheckPasswordSignInAsync(user, "wrong", lockoutOnFailure: true);

        var reloaded = (await Users.FindByIdAsync(user.UserId))!;
        Assert.True(await Users.IsLockedOutAsync(reloaded));
        Assert.True((await SignIn.CheckPasswordSignInAsync(reloaded, Password, lockoutOnFailure: true)).IsLockedOut);
    }

    [Fact]
    public async Task Duplicate_names_and_stale_updates_are_rejected()
    {
        var user = await NewUser();
        var dup = await Users.CreateAsync(new AppUser { UserName = user.UserName.ToUpperInvariant(), DisplayName = "x" }, Password);
        Assert.Contains(dup.Errors, e => e.Code == nameof(IdentityErrorDescriber.DuplicateUserName));

        var a = (await Users.FindByIdAsync(user.UserId))!;
        var b = (await Users.FindByIdAsync(user.UserId))!;
        Assert.True((await Users.UpdateSecurityStampAsync(a)).Succeeded);
        var stale = await Users.UpdateSecurityStampAsync(b);
        Assert.Contains(stale.Errors, e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure));
    }

    [Fact]
    public async Task Users_cannot_be_deleted()
    {
        var user = await NewUser();
        Assert.False((await Users.DeleteAsync(user)).Succeeded);
        Assert.NotNull(await Users.FindByIdAsync(user.UserId));
    }

    public void Dispose() => _sp.Dispose();
}
