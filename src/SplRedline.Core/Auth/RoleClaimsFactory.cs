using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace SplRedline.Core.Auth;

// AddIdentityCore without AddRoles puts no role claims in the cookie; this adds them from the user store
public sealed class RoleClaimsFactory(UserManager<AppUser> users, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<AppUser>(users, options)
{
    public const string DisplayNameClaim = "display_name";

    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var id = await base.GenerateClaimsAsync(user);
        foreach (var role in await UserManager.GetRolesAsync(user))
            id.AddClaim(new Claim(Options.ClaimsIdentity.RoleClaimType, role));
        id.AddClaim(new Claim(DisplayNameClaim, user.DisplayName));
        return id;
    }
}

public static class AuthSetup
{
    // shared by web app, cli and tests so lockout and password rules never drift
    public static IdentityBuilder AddSplRedlineIdentity(this IServiceCollection services, string appConnectionString)
    {
        services.AddScoped<IUserStore<AppUser>>(_ => new DapperUserStore(appConnectionString));
        return services.AddIdentityCore<AppUser>(o =>
            {
                o.Password.RequiredLength = 12;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                o.Lockout.AllowedForNewUsers = true;
            })
            .AddClaimsPrincipalFactory<RoleClaimsFactory>();
    }
}
