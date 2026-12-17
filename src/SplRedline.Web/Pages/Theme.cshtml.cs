using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SplRedline.Web.Pages;

// stores the colour theme choice in a cookie; post only, antiforgery checked
public class ThemeModel : PageModel
{
    public IActionResult OnGet() => NotFound();

    public IActionResult OnPost(string? theme, string? returnUrl)
    {
        if (Format.Theme(theme) is { } pinned)
            Response.Cookies.Append(Format.ThemeCookie, pinned, new CookieOptions
            {
                HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = Request.IsHttps, IsEssential = true,
                MaxAge = TimeSpan.FromDays(365),
            });
        else
            Response.Cookies.Delete(Format.ThemeCookie);
        return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl : "/");
    }
}
