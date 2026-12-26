using Microsoft.AspNetCore.Hosting;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SplRedline.Core.Import;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using SplRedline.Core.Auth;
using SplRedline.Core.Evidence;

namespace SplRedline.Tests;

public sealed class WebFixture : IAsyncLifetime
{
    readonly SqlServerFixture _sql = new();
    WebApplicationFactory<Program> _factory = null!;
    public WebApplicationFactory<Program> Factory => _factory;
    public HttpClient Client { get; private set; } = null!;
    public static readonly string Password = $"Aa1-{Guid.NewGuid():N}";
    // separate product for change-control tests so read-only tests keep a fixed history
    public Guid WorkflowSetId { get; } = Guid.NewGuid();
    public Guid ApiSetId { get; } = Guid.NewGuid();

    // fresh cookie jar per caller, so one test's sign-in never leaks into another
    public HttpClient NewClient() => _factory.CreateClient();
    public HttpClient NewClientNoRedirect() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public async Task<string> CreateUserAsync(params string[] roles)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser { UserName = $"u{Guid.NewGuid():N}"[..12], DisplayName = $"Demo {string.Join("+", roles)}" };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        foreach (var r in roles)
            Assert.True((await users.AddToRoleAsync(user, r)).Succeeded);
        return user.UserName;
    }
    public Dictionary<int, int> VersionIds { get; } = [];

    public async Task InitializeAsync()
    {
        await _sql.InitializeAsync();
        await new LabelImporter(new FixtureSource(3, 20, 35, 36), _sql.AppCs).ImportAsync(SplParserTests.LisinoprilSetId, "test");
        await new LabelImporter(new FixtureSource(35) { SetId = WorkflowSetId }, _sql.AppCs).ImportAsync(WorkflowSetId, "test");
        await new LabelImporter(new FixtureSource(35) { SetId = ApiSetId }, _sql.AppCs).ImportAsync(ApiSetId, "test");
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:App", _sql.AppCs));
        Client = _factory.CreateClient();

        var versions = await Client.GetFromJsonAsync<JsonElement[]>($"/api/v1/products/{SplParserTests.LisinoprilSetId}/versions");
        foreach (var v in versions!)
            VersionIds[v.GetProperty("splVersion").GetInt32()] = v.GetProperty("labelVersionId").GetInt32();
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _sql.DisposeAsync();
    }
}

public class WebTests(WebFixture web) : IClassFixture<WebFixture>
{
    HttpClient Client => web.Client;

    [Fact]
    public async Task Dashboard_requires_login_and_shows_team_queues_without_audit_access()
    {
        Assert.Equal(HttpStatusCode.Redirect, (await web.NewClientNoRedirect().GetAsync("/dashboard")).StatusCode);
        var reviewer = await SignedIn(Roles.Reviewer);
        var response = await reviewer.GetAsync("/dashboard?queue=reviews");
        Assert.True(response.Headers.CacheControl?.NoStore);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("<h2>Pending reviews</h2>", html);
        Assert.Contains("Pending approvals", html);
        Assert.Contains("Recent activity", html);
        Assert.DoesNotContain("href=\"/audit\"", html);
        Assert.Contains("<h2>Overdue</h2>", await reviewer.GetStringAsync("/dashboard?queue=overdue"));
    }
    string Compare(int from, int to) => $"/compare?from={web.VersionIds[from]}&to={web.VersionIds[to]}";

    [Fact]
    public async Task Pages_render_real_label_data()
    {
        Assert.Contains(">Lisinopril tablet<", await Client.GetStringAsync("/"));
        Assert.Contains("vs v35", await Client.GetStringAsync($"/products/{SplParserTests.LisinoprilSetId}"));

        var label = await Client.GetStringAsync($"/versions/{web.VersionIds[36]}");
        Assert.Contains("2 DOSAGE AND ADMINISTRATION", label);
        Assert.Contains("<table>", label);
    }

    [Fact]
    public async Task Republished_version_shows_no_text_change_but_different_hash()
    {
        var html = await Client.GetStringAsync(Compare(35, 36));
        Assert.Contains("No label text change.", html);
        Assert.Contains("SPL markup changed", html);
    }

    [Fact]
    public async Task Format_conversion_shows_redline_and_requires_review()
    {
        var html = await Client.GetStringAsync(Compare(20, 35));
        Assert.Contains("Reviewer signature required", html);
        Assert.Contains("<del><span class=\"sr-only\">deleted: </span>", html);
        Assert.Contains("<ins><span class=\"sr-only\">inserted: </span>", html);
    }

    [Fact]
    public async Task Diff_api_returns_changes_and_404s()
    {
        var diff = await Client.GetFromJsonAsync<JsonElement>($"/api/v1/diff?from={web.VersionIds[20]}&to={web.VersionIds[35]}");
        Assert.True(diff.GetProperty("requiresReview").GetBoolean());
        Assert.DoesNotContain(diff.GetProperty("sections").EnumerateArray(), s => s.GetProperty("kind").GetString() == "Unchanged");

        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync("/api/v1/diff?from=1&to=999999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync("/versions/999999")).StatusCode);
    }

    [Fact]
    public async Task Responses_carry_content_security_policy()
    {
        var resp = await Client.GetAsync("/");
        Assert.Contains("default-src 'self'", resp.Headers.GetValues("Content-Security-Policy").Single());
    }

    static async Task<HttpResponseMessage> PostForm(HttpClient client, string getUrl, string postUrl, Dictionary<string, string> fields)
    {
        var page = await client.GetStringAsync(getUrl);
        fields["__RequestVerificationToken"] = Regex.Match(page, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        return await client.PostAsync(postUrl, new FormUrlEncodedContent(fields));
    }

    static Task<HttpResponseMessage> Login(HttpClient client, string user, string password) =>
        PostForm(client, "/account/login", "/account/login", new() { ["UserName"] = user, ["Password"] = password });

    async Task<HttpClient> SignedIn(params string[] roles)
    {
        var client = web.NewClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(client, await web.CreateUserAsync(roles), WebFixture.Password)).StatusCode);
        return client;
    }

    // posts a form on the page, carrying the page's content hash the way the browser does
    static async Task<(HttpStatusCode Status, string Html)> Sign(HttpClient client, string page, string handler, string password)
    {
        var html = await client.GetStringAsync(page);
        var hash = Regex.Match(html, "name=\"ExpectedHash\" value=\"([0-9A-F]{64})\"").Groups[1].Value;
        var resp = await PostForm(client, page, $"{page}?handler={handler}", new() { ["ExpectedHash"] = hash, ["Password"] = password });
        return (resp.StatusCode, await resp.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Sign_in_shows_roles_and_sign_out_ends_session()
    {
        var name = await web.CreateUserAsync(Roles.Reviewer);
        var client = web.NewClient();

        var bad = await (await Login(client, name, "wrong-password-1")).Content.ReadAsStringAsync();
        Assert.Contains("Sign-in failed", bad);
        Assert.Contains("Sign-in failed", await (await Login(client, "nobody-here", "wrong-password-1")).Content.ReadAsStringAsync());

        var home = await (await Login(client, name, WebFixture.Password)).Content.ReadAsStringAsync();
        Assert.Contains(">Lisinopril tablet<", home);
        Assert.Contains("Demo Reviewer", home);
        Assert.Contains("<span class=\"roles\">Reviewer</span>", home);

        var after = await (await PostForm(client, "/", "/account/logout", [])).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Demo Reviewer", after);
        Assert.Contains("href=\"/account/login\"", after);
    }

    [Fact]
    public async Task Health_check_executes_a_required_proc_as_the_app_login()
    {
        var resp = await Client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("Healthy", await resp.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Production_marks_cookies_secure_and_hides_errors()
    {
        await using var prod = web.Factory.WithWebHostBuilder(b => b.UseEnvironment("Production"));
        var client = prod.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://labels.example"), AllowAutoRedirect = false });
        var login = await client.GetAsync("/account/login");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.All(login.Headers.GetValues("Set-Cookie"), c => Assert.Contains("secure", c, StringComparison.OrdinalIgnoreCase));
        // hsts skips localhost by design, hence the example host
        Assert.True(login.Headers.Contains("Strict-Transport-Security"));

        var http = prod.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/versions/999999")).StatusCode);
    }

    [Fact]
    public async Task Theme_choice_is_a_cookie_and_redirects_stay_local()
    {
        var client = web.NewClient();
        Assert.Contains("<html lang=\"en\">", await client.GetStringAsync("/"));
        Assert.Contains("aria-label=\"Switch to dark theme\"", await client.GetStringAsync("/"));

        var dark = await PostForm(client, "/", "/theme", new() { ["theme"] = "dark", ["returnUrl"] = "/account/login" });
        Assert.Equal("/account/login", dark.RequestMessage!.RequestUri!.AbsolutePath);
        var html = await dark.Content.ReadAsStringAsync();
        Assert.Contains("<html lang=\"en\" class=\"theme-dark\">", html);

        // unknown values fall back to the system setting; foreign return urls go home
        var noFollow = web.NewClientNoRedirect();
        var resp = await PostForm(noFollow, "/", "/theme", new() { ["theme"] = "<script>", ["returnUrl"] = "https://evil.example/" });
        Assert.Equal("/", resp.Headers.Location!.ToString());
        Assert.Contains(resp.Headers.GetValues("Set-Cookie"), c => c.StartsWith("splredline.theme=;"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/theme")).StatusCode);
    }

    [Fact]
    public async Task Sign_out_needs_post_with_antiforgery_and_redirects_stay_local()
    {
        var client = web.NewClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/account/logout")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/account/logout", new FormUrlEncodedContent([]))).StatusCode);

        var name = await web.CreateUserAsync(Roles.Author);
        var noFollow = web.NewClientNoRedirect();
        var page = await noFollow.GetStringAsync("/account/login");
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        var resp = await noFollow.PostAsync("/account/login?returnUrl=https%3A%2F%2Fevil.example%2F", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = name, ["Password"] = WebFixture.Password, ["__RequestVerificationToken"] = token,
        }));
        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.Equal("/", resp.Headers.Location?.OriginalString);
        Assert.Contains("httponly", string.Join(";", resp.Headers.GetValues("Set-Cookie")).ToLowerInvariant());
    }

    [Fact]
    public async Task Change_moves_from_draft_to_effective_through_the_pages()
    {
        var product = $"/products/{web.WorkflowSetId}";
        var author = await SignedIn(Roles.Author);
        var start = await PostForm(author, product, $"{product}?handler=Start",
            new() { ["ChangeTitle"] = "Boxed warning wording", ["Justification"] = "Test change" });
        var page = start.RequestMessage!.RequestUri!.AbsolutePath;
        Assert.Matches("^/versions/\\d+$", page);
        Assert.Contains("Label change", await start.Content.ReadAsStringAsync());

        // edit the first section through its form, keeping what was there
        var html = await author.GetStringAsync(page);
        var edit = Regex.Match(html, $"{page}/sections/\\d+/edit").Value;
        var form = await author.GetStringAsync(edit);
        // parse the textarea as a browser does: one newline after the opening tag is dropped
        var raw = Regex.Match(form, "<textarea[^>]*name=\"ContentXml\"[^>]*>(.*?)</textarea>", RegexOptions.Singleline).Groups[1].Value;
        var xml = WebUtility.HtmlDecode(raw.StartsWith('\n') ? raw[1..] : raw);
        var hash = Regex.Match(form, "name=\"ExpectedHash\" value=\"([0-9A-F]{64})\"").Groups[1].Value;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostForm(author, edit, edit,
            new() { ["ContentXml"] = "<paragraph>unclosed", ["ExpectedHash"] = hash })).StatusCode);
        // saving untouched text keeps the hash, so the form round trip is lossless
        Assert.Equal(HttpStatusCode.OK, (await PostForm(author, edit, edit, new() { ["ContentXml"] = xml, ["ExpectedHash"] = hash })).StatusCode);
        Assert.Contains($"value=\"{hash}\"", await author.GetStringAsync(edit));
        Assert.Equal(HttpStatusCode.OK, (await PostForm(author, edit, edit,
            new() { ["ContentXml"] = xml + "<paragraph>Added by test.</paragraph>", ["ExpectedHash"] = hash })).StatusCode);
        var edited = await author.GetStringAsync(page);
        Assert.Contains("Added by test.", edited);
        // gist in the rail links the one changed section, and the section carries the click-through
        var sectionId = Regex.Match(edit, "/sections/(\\d+)/edit").Groups[1].Value;
        Assert.Contains("1 modified · 0 added · 0 removed", edited);
        Assert.Matches($"<ol class=\"gist-list\">\\s*<li>\\s*<a href=\"#s{sectionId}\">", edited);
        Assert.Contains($"<section id=\"s{sectionId}\" class=\"label-section changed\">", edited);
        Assert.Contains("Change 1 of 1", edited);

        Assert.Equal(HttpStatusCode.OK, (await Sign(author, page, "Submit", WebFixture.Password)).Status);

        var reviewer = await SignedIn(Roles.Reviewer);
        Assert.Equal(HttpStatusCode.OK, (await Sign(reviewer, page, "Review", WebFixture.Password)).Status);

        var qa = await SignedIn(Roles.QAApprover);
        var wrong = await Sign(qa, page, "Approve", "not-the-password");
        Assert.Equal(HttpStatusCode.Forbidden, wrong.Status);
        Assert.Contains("Password did not match", wrong.Html);
        Assert.Equal(HttpStatusCode.OK, (await Sign(qa, page, "Approve", WebFixture.Password)).Status);

        var effective = await PostForm(qa, page, $"{page}?handler=Effective", new() { ["EffectiveDate"] = "2026-12-17" });
        var done = await effective.Content.ReadAsStringAsync();
        Assert.Contains("Now Effective.", done);
        Assert.Contains("<span class=\"badge s-effective\">Effective</span>", done);
        Assert.Equal(3, Regex.Matches(done, "Matches current content").Count);

        Assert.Contains("Download evidence ZIP", done);
        Assert.Equal(HttpStatusCode.Forbidden, (await author.GetAsync($"{page}?handler=Evidence")).StatusCode);
        var bundle = await qa.GetAsync($"{page}?handler=Evidence");
        Assert.Equal(HttpStatusCode.OK, bundle.StatusCode);
        Assert.Equal("application/zip", bundle.Content.Headers.ContentType!.MediaType);
        Assert.Contains("attachment", bundle.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Contains("no-store", bundle.Headers.CacheControl!.ToString());
        var verified = EvidenceArchive.Verify(new MemoryStream(await bundle.Content.ReadAsByteArrayAsync()));
        Assert.True(verified.Success, string.Join(Environment.NewLine, verified.Errors));

        Assert.Contains("MadeEffective", await qa.GetStringAsync("/audit"));
        Assert.Equal(HttpStatusCode.Forbidden, (await author.GetAsync("/audit")).StatusCode);
        Assert.Contains("Superseded", await author.GetStringAsync(product));
    }

    [Fact]
    public async Task Admin_creates_grants_and_deactivates_users_through_the_page()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await (await SignedIn(Roles.Author)).GetAsync("/admin/users")).StatusCode);
        var admin = await SignedIn(Roles.Admin);
        Assert.Contains("href=\"/admin/users\"", await admin.GetStringAsync("/"));

        var name = $"n{Guid.NewGuid():N}"[..10];
        Dictionary<string, string> NewUser(string password) =>
            new() { ["NewUserName"] = name, ["NewDisplayName"] = "New Person", ["NewPassword"] = password, ["NewRoles"] = Roles.Author };
        var weak = await PostForm(admin, "/admin/users", "/admin/users?handler=Create", NewUser("short"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, weak.StatusCode);
        Assert.DoesNotContain(name, (await (await admin.GetAsync("/admin/users")).Content.ReadAsStringAsync()));

        var page = await (await PostForm(admin, "/admin/users", "/admin/users?handler=Create", NewUser(WebFixture.Password))).Content.ReadAsStringAsync();
        Assert.Contains($"Created {name}.", page);
        Assert.Contains("<span class=\"roles\">Author</span>", await (await Login(web.NewClient(), name, WebFixture.Password)).Content.ReadAsStringAsync());

        string IdOf(string html, string marker) =>
            Regex.Match(html, Regex.Escape(marker) + ".*?name=\"userId\" value=\"([^\"]+)\"", RegexOptions.Singleline).Groups[1].Value;
        var (userId, me) = (IdOf(page, $"{name}</span>"), IdOf(page, "(you)"));

        Assert.Contains("Granted Reviewer.", await (await PostForm(admin, "/admin/users", "/admin/users?handler=Role",
            new() { ["userId"] = userId, ["role"] = Roles.Reviewer, ["grant"] = "true" })).Content.ReadAsStringAsync());
        var ownAdmin = await PostForm(admin, "/admin/users", "/admin/users?handler=Role", new() { ["userId"] = me, ["role"] = Roles.Admin, ["grant"] = "false" });
        Assert.Equal(HttpStatusCode.Conflict, ownAdmin.StatusCode);
        Assert.Contains("cannot remove your own Admin role", await ownAdmin.Content.ReadAsStringAsync());

        Assert.Contains("Account deactivated", await (await PostForm(admin, "/admin/users", "/admin/users?handler=Active",
            new() { ["userId"] = userId, ["active"] = "false" })).Content.ReadAsStringAsync());
        Assert.Contains("Sign-in failed", await (await Login(web.NewClient(), name, WebFixture.Password)).Content.ReadAsStringAsync());

        var audit = await admin.GetStringAsync("/audit");
        Assert.Contains("RoleGranted", audit);
        Assert.Contains("UserDeactivated", audit);
    }

    [Fact]
    public async Task Anonymous_posts_are_sent_to_sign_in()
    {
        var client = web.NewClientNoRedirect();
        var page = $"/versions/{web.VersionIds[36]}";
        // the page shows no forms to anonymous users, so borrow a valid antiforgery pair from the login page
        var resp = await PostForm(client, "/account/login", $"{page}?handler=Approve", new() { ["Password"] = "x", ["ExpectedHash"] = new string('0', 64) });
        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.Contains("/account/login", resp.Headers.Location!.ToString());
    }
}
