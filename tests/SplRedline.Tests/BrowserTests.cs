using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;
using SplRedline.Core.Auth;
using SplRedline.Core.Import;

namespace SplRedline.Tests;

// real kestrel + chromium, because axe and layout checks need a rendering engine
public sealed class BrowserFixture : IAsyncLifetime
{
    readonly SqlServerFixture _sql = new();
    WebApplicationFactory<Program> _factory = null!;
    IPlaywright _playwright = null!;
    public IBrowser Browser { get; private set; } = null!;
    public string BaseUrl { get; private set; } = "";
    public Guid SetId { get; } = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        // downloads chromium once into the playwright cache, no-op afterwards
        if (Microsoft.Playwright.Program.Main(["install", "chromium"]) != 0)
            throw new InvalidOperationException("playwright could not install chromium");

        await _sql.InitializeAsync();
        await new LabelImporter(new FixtureSource(35, 36) { SetId = SetId }, _sql.AppCs).ImportAsync(SetId, "test");
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:App", _sql.AppCs));
        _factory.UseKestrel(0);
        _factory.StartServer();
        BaseUrl = _factory.ClientOptions.BaseAddress.ToString().TrimEnd('/');

        _playwright = await Playwright.CreateAsync();
        Browser = await _playwright.Chromium.LaunchAsync();
    }

    public async Task<string> CreateUserAsync(params string[] roles)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser { UserName = $"u{Guid.NewGuid():N}"[..12], DisplayName = $"Demo {string.Join("+", roles)}" };
        Assert.True((await users.CreateAsync(user, WebFixture.Password)).Succeeded);
        foreach (var r in roles)
            Assert.True((await users.AddToRoleAsync(user, r)).Succeeded);
        return user.UserName;
    }

    public async Task DisposeAsync()
    {
        await Browser.DisposeAsync();
        _playwright.Dispose();
        await _factory.DisposeAsync();
        await _sql.DisposeAsync();
    }
}

public class BrowserTests(BrowserFixture fx) : IClassFixture<BrowserFixture>
{
    static readonly AxeRunOptions Wcag21AA = new()
    {
        RunOnly = new RunOnlyOptions { Type = "tag", Values = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"] },
    };

    async Task<IPage> NewPage(int width = 1280, ColorScheme scheme = ColorScheme.Light)
    {
        var context = await fx.Browser.NewContextAsync(new() { BaseURL = fx.BaseUrl, ViewportSize = new() { Width = width, Height = 900 }, ColorScheme = scheme });
        return await context.NewPageAsync();
    }

    async Task<string[]> PublicPaths()
    {
        var page = await NewPage();
        await page.GotoAsync($"/products/{fx.SetId}");
        var versions = await page.Locator("table a[href^='/versions/']").EvaluateAllAsync<string[]>("els => els.map(e => e.getAttribute('href'))");
        await page.Context.CloseAsync();
        return ["/", $"/products/{fx.SetId}", versions[0], $"/compare?from={versions[^1].Split('/')[^1]}&to={versions[0].Split('/')[^1]}", "/account/login"];
    }

    static async Task AssertAccessible(IPage page)
    {
        var result = await page.RunAxe(Wcag21AA);
        var found = result.Violations.Select(v => $"{v.Id} ({v.Impact}): {v.Help} at {string.Join(", ", v.Nodes.Select(n => n.Target.ToString()))}");
        Assert.True(result.Violations.Length == 0, $"{page.Url}\n{string.Join("\n", found)}");
    }

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public async Task Public_pages_pass_axe_wcag21_aa(ColorScheme scheme)
    {
        var page = await NewPage(scheme: scheme);
        foreach (var path in await PublicPaths())
        {
            await page.GotoAsync(path);
            await AssertAccessible(page);
        }
    }

    // wcag 1.4.10 reflow: 320 css px wide without two-dimensional page scrolling
    [Fact]
    public async Task Public_pages_reflow_at_320px()
    {
        var page = await NewPage(width: 320);
        foreach (var path in await PublicPaths())
        {
            await page.GotoAsync(path);
            var overflow = await page.EvaluateAsync<int>("document.documentElement.scrollWidth - document.documentElement.clientWidth");
            // lists containers whose content spills past them, so a failure points at the culprit
            var culprits = overflow <= 0 ? "" : await page.EvaluateAsync<string>("""
                [...document.querySelectorAll('main *')]
                  .filter(e => e.scrollWidth > e.clientWidth + 1 && getComputedStyle(e).overflowX === 'visible')
                  .slice(-3).map(e => `${e.tagName.toLowerCase()}${e.id ? '#' + e.id : ''}${e.className ? '.' + e.className : ''} ${e.scrollWidth}/${e.clientWidth}px`).join(', ')
                """);
            Assert.True(overflow <= 0, $"{path} scrolls sideways by {overflow}px: {culprits}");
        }
    }

    [Fact]
    public async Task Product_filter_updates_as_you_type_and_works_without_script()
    {
        var page = await NewPage();
        await page.GotoAsync("/");
        var row = page.Locator($"tr:has(a[href='/products/{fx.SetId}'])");
        var labeler = (await row.Locator("td").Nth(1).InnerTextAsync()).Trim();

        await page.Locator("#q").FillAsync("no such product zz");
        await Expect(row).ToBeHiddenAsync();
        await Expect(page.Locator("#no-match")).ToBeVisibleAsync();
        Assert.Contains("q=no", page.Url);

        await page.Locator("#q").FillAsync(labeler.ToUpperInvariant());
        await Expect(row).ToBeVisibleAsync();
        await Expect(page.Locator("#no-match")).ToBeHiddenAsync();

        await page.Locator("#q").FillAsync("");
        await Expect(row).ToBeVisibleAsync();
        Assert.DoesNotContain("q=", page.Url);
        Assert.Equal(0, await page.Locator("form[role=search] button, form[role=search] a").CountAsync());

        var noScript = await fx.Browser.NewContextAsync(new() { BaseURL = fx.BaseUrl, JavaScriptEnabled = false });
        var plain = await noScript.NewPageAsync();
        await plain.GotoAsync("/?q=no+such+product+zz");
        await Expect(plain.Locator($"tr:has(a[href='/products/{fx.SetId}'])")).ToBeHiddenAsync();
        await Expect(plain.Locator("#no-match")).ToBeVisibleAsync();
        await noScript.CloseAsync();
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task First_tab_stop_is_a_visible_skip_link()
    {
        var page = await NewPage();
        await page.GotoAsync($"/products/{fx.SetId}");
        await page.Keyboard.PressAsync("Tab");
        var skip = page.Locator(":focus");
        Assert.Equal("Skip to content", (await skip.InnerTextAsync()).Trim());
        Assert.True((await skip.BoundingBoxAsync())!.Width > 1, "skip link stays off screen when focused");
        await page.Keyboard.PressAsync("Enter");
        Assert.EndsWith("#main", page.Url);
    }

    // author path through a real browser, with axe on every page that carries forms
    [Fact]
    public async Task Author_creates_edits_and_submits_a_change_and_every_step_passes_axe()
    {
        var author = await fx.CreateUserAsync(Roles.Author);
        var page = await NewPage();

        await page.GotoAsync($"/account/login?ReturnUrl=/products/{fx.SetId}");
        await page.GetByLabel("User name").FillAsync(author);
        await page.GetByLabel("Password").FillAsync(WebFixture.Password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await AssertAccessible(page);

        await page.GetByText("Start a label change").ClickAsync();
        await page.GetByLabel("Change title").FillAsync("Browser test change");
        await page.GetByLabel("Justification").FillAsync("Exercises the author path in chromium");
        await page.GetByRole(AriaRole.Button, new() { Name = "Create draft from Effective label" }).ClickAsync();
        await Assertions.Expect(page.Locator("h1 .badge")).ToHaveTextAsync("Draft");
        await AssertAccessible(page);

        await page.Locator("a.edit-link", new() { HasText = "Hypertension" }).First.ClickAsync();
        await AssertAccessible(page);
        var xml = page.GetByLabel("SPL XML");
        var original = await xml.InputValueAsync();
        var at = original.IndexOf("</paragraph>", StringComparison.Ordinal);
        Assert.True(at > 0, "hypertension section has no paragraph to edit");
        await xml.FillAsync(original.Insert(at, " Edited in a browser test."));
        await page.GetByRole(AriaRole.Button, new() { Name = "Save section" }).ClickAsync();
        await Assertions.Expect(page.Locator(".spl", new() { HasText = "Edited in a browser test." })).ToHaveCountAsync(1);

        // the gist stays beside the label while scrolling and jumps to the change
        await page.Mouse.WheelAsync(0, 4000);
        var gistLink = page.Locator(".gist-list a", new() { HasText = "Hypertension" });
        await Assertions.Expect(gistLink).ToBeInViewportAsync();
        await gistLink.ClickAsync();
        await Assertions.Expect(page.Locator(".label-section.changed .change-nav")).ToBeInViewportAsync();
        await Assertions.Expect(page.Locator(".change-nav").First).ToContainTextAsync("Change 1 of 1");

        await page.Locator("#pw-Submit").FillAsync(WebFixture.Password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign and submit for review" }).ClickAsync();
        await Assertions.Expect(page.Locator("h1 .badge")).ToHaveTextAsync("In review");
        await AssertAccessible(page);

        var changePath = new Uri(page.Url).AbsolutePath;
        await page.GetByRole(AriaRole.Link, new() { Name = "Dashboard" }).ClickAsync();
        await Assertions.Expect(page.Locator($".change-list:not(.activity) a[href='{changePath}']")).ToBeVisibleAsync();
        await AssertAccessible(page);
        await page.SetViewportSizeAsync(320, 740);
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= document.documentElement.clientWidth"));
    }

    // dark mode pinned by the footer switch, account menu opened from the keyboard, user admin page, sign out from the menu
    [Fact]
    public async Task Audit_trail_account_menu_and_user_admin_pass_axe_in_dark_mode()
    {
        var admin = await fx.CreateUserAsync(Roles.Admin);
        var page = await NewPage();
        await page.GotoAsync("/account/login?ReturnUrl=/audit");
        await page.GetByLabel("User name").FillAsync(admin);
        await page.GetByLabel("Password").FillAsync(WebFixture.Password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Audit trail");

        // one icon button, and it always offers the theme not in effect
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Switch to light theme" })).ToBeHiddenAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Switch to dark theme" }).ClickAsync();
        await Assertions.Expect(page.Locator("html")).ToHaveClassAsync("theme-dark");
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Switch to dark theme" })).ToBeHiddenAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Switch to light theme" })).ToBeVisibleAsync();
        Assert.Equal("rgb(11, 17, 32)", await page.EvaluateAsync<string>("getComputedStyle(document.body).backgroundColor"));

        var signOut = page.GetByRole(AriaRole.Button, new() { Name = "Sign out" });
        await Assertions.Expect(signOut).ToBeHiddenAsync();
        await page.Locator(".user-menu > summary").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(signOut).ToBeVisibleAsync();
        await AssertAccessible(page);

        await page.GetByRole(AriaRole.Link, new() { Name = "Users" }).ClickAsync();
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Users");
        await page.GetByText("Add a user").ClickAsync();
        await AssertAccessible(page);

        await page.Locator(".user-menu > summary").ClickAsync();
        await signOut.ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "Sign in" })).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("html")).ToHaveClassAsync("theme-dark");
    }
}
