using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using SplRedline.Core.Auth;

namespace SplRedline.Web;

// signature ceremony: the signed-in user re-enters the password; failures count toward lockout
public sealed class Signing(UserManager<AppUser> users, SignInManager<AppUser> signIn)
{
    public async Task<string?> VerifyAsync(ClaimsPrincipal principal, string? password)
    {
        if (string.IsNullOrEmpty(password) || await users.GetUserAsync(principal) is not { } user)
            return null;
        var result = await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        return result.Succeeded ? user.UserId : null;
    }
}
