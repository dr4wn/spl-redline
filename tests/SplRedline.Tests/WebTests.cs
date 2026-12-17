using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SplRedline.Core.Import;
using Microsoft.AspNetCore.Mvc.Testing;

namespace SplRedline.Tests;

public sealed class WebFixture : IAsyncLifetime
{
    readonly SqlServerFixture _sql = new();
    WebApplicationFactory<Program> _factory = null!;
    public HttpClient Client { get; private set; } = null!;
    public Dictionary<int, int> VersionIds { get; } = [];

    public async Task InitializeAsync()
    {
        await _sql.InitializeAsync();
        await new LabelImporter(new FixtureSource(3, 20, 35, 36), _sql.AppCs).ImportAsync(SplParserTests.LisinoprilSetId, "test");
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
    string Compare(int from, int to) => $"/compare?from={web.VersionIds[from]}&to={web.VersionIds[to]}";

    [Fact]
    public async Task Pages_render_real_label_data()
    {
        Assert.Contains("LISINOPRIL TABLET", await Client.GetStringAsync("/"));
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
}
