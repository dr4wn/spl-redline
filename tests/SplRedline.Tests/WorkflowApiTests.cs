using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SplRedline.Core.Auth;

namespace SplRedline.Tests;

public class WorkflowApiTests(WebFixture web) : IClassFixture<WebFixture>
{
    async Task<HttpClient> Session(params string[] roles)
    {
        var client = web.NewClientNoRedirect();
        var resp = await client.PostAsJsonAsync("/api/v1/session", new { userName = await web.CreateUserAsync(roles), password = WebFixture.Password });
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return client;
    }

    static async Task<JsonElement> Json(HttpResponseMessage resp, HttpStatusCode expected)
    {
        var body = await resp.Content.ReadAsStringAsync();
        Assert.True(resp.StatusCode == expected, $"{(int)resp.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement;
    }

    static string Status(JsonElement workflow) => workflow.GetProperty("header").GetProperty("status").GetString()!;
    static string Hash(JsonElement workflow) => workflow.GetProperty("header").GetProperty("currentHash").GetString()!;

    [Fact]
    public async Task Anonymous_and_form_posts_are_refused_without_redirects()
    {
        var anon = web.NewClientNoRedirect();
        var create = await anon.PostAsJsonAsync($"/api/v1/products/{web.ApiSetId}/changes", new { title = "x", justification = "y" });
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/audit")).StatusCode);

        // a cross-site html form can only send form encodings, which the json endpoints reject
        var form = await anon.PostAsync("/api/v1/session", new FormUrlEncodedContent(new Dictionary<string, string> { ["userName"] = "a", ["password"] = "b" }));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, form.StatusCode);

        var wrong = await anon.PostAsJsonAsync("/api/v1/session", new { userName = "nobody", password = "wrong-password-1" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        var author = await Session(Roles.Author);
        Assert.Equal(HttpStatusCode.Forbidden, (await author.GetAsync("/api/v1/audit")).StatusCode);

        var openApi = await anon.GetStringAsync("/openapi/v1.json");
        foreach (var path in new[] { "/api/v1/session", "/api/v1/products/{setId}/changes", "/api/v1/versions/{id}/sections/{sectionId}",
                     "/api/v1/versions/{id}/approve", "/api/v1/versions/{id}/send-back", "/api/v1/audit" })
            Assert.Contains($"\"{path}\"", openApi);
    }

    [Fact]
    public async Task Change_runs_from_draft_to_effective_over_the_api()
    {
        var author = await Session(Roles.Author);
        var draft = await Json(await author.PostAsJsonAsync($"/api/v1/products/{web.ApiSetId}/changes",
            new { title = "Api change", justification = "Driven by the REST API" }), HttpStatusCode.Created);
        var id = draft.GetProperty("header").GetProperty("labelVersionId").GetInt32();
        Assert.Equal("Draft", Status(draft));

        // edit a high-risk section, so the reviewer signature becomes mandatory
        var version = await Json(await author.GetAsync($"/api/v1/versions/{id}"), HttpStatusCode.OK);
        var section = version.GetProperty("sections").EnumerateArray()
            .First(s => s.GetProperty("isHighRisk").GetBoolean() && s.GetProperty("contentXml").GetString()!.Contains("<paragraph"));
        var sectionId = section.GetProperty("labelSectionId").GetInt32();
        var xml = section.GetProperty("contentXml").GetString()! + "<paragraph>Added over the API.</paragraph>";

        var stale = await author.PutAsJsonAsync($"/api/v1/versions/{id}/sections/{sectionId}", new { contentXml = xml, expectedHash = new string('0', 64) });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var saved = await Json(await author.PutAsJsonAsync($"/api/v1/versions/{id}/sections/{sectionId}",
            new { contentXml = xml, expectedHash = Hash(draft) }), HttpStatusCode.OK);
        var hash = saved.GetProperty("contentHash").GetString()!;
        Assert.NotEqual(Hash(draft), hash);

        var wrongPassword = await author.PostAsJsonAsync($"/api/v1/versions/{id}/submit", new { password = "not-the-password", expectedHash = hash });
        Assert.Equal(HttpStatusCode.Forbidden, wrongPassword.StatusCode);
        var submitted = await Json(await author.PostAsJsonAsync($"/api/v1/versions/{id}/submit", new { password = WebFixture.Password, expectedHash = hash }), HttpStatusCode.OK);
        Assert.Equal("InReview", Status(submitted));
        Assert.True(submitted.GetProperty("header").GetProperty("requiresReview").GetBoolean());

        // the author cannot approve their own change, and qa cannot approve before the review signature
        Assert.Equal(HttpStatusCode.Forbidden, (await author.PostAsJsonAsync($"/api/v1/versions/{id}/approve", new { password = WebFixture.Password, expectedHash = hash })).StatusCode);
        var qa = await Session(Roles.QAApprover);
        Assert.Equal(HttpStatusCode.Conflict, (await qa.PostAsJsonAsync($"/api/v1/versions/{id}/approve", new { password = WebFixture.Password, expectedHash = hash })).StatusCode);

        var reviewer = await Session(Roles.Reviewer);
        await Json(await reviewer.PostAsJsonAsync($"/api/v1/versions/{id}/review", new { password = WebFixture.Password, expectedHash = hash }), HttpStatusCode.OK);
        var approved = await Json(await qa.PostAsJsonAsync($"/api/v1/versions/{id}/approve", new { password = WebFixture.Password, expectedHash = hash }), HttpStatusCode.OK);
        Assert.Equal("Approved", Status(approved));

        var effective = await Json(await qa.PostAsJsonAsync($"/api/v1/versions/{id}/effective", new { effectiveDate = "2026-12-18" }), HttpStatusCode.OK);
        Assert.Equal("Effective", Status(effective));
        var signatures = effective.GetProperty("signatures").EnumerateArray().ToList();
        Assert.Equal(["Authored", "Reviewed", "Approved"], signatures.Select(s => s.GetProperty("meaning").GetString()));
        Assert.All(signatures, s => Assert.True(s.GetProperty("matchesContent").GetBoolean()));

        var audit = await Json(await qa.GetAsync("/api/v1/audit?take=20"), HttpStatusCode.OK);
        Assert.Contains(audit.EnumerateArray(), e => e.GetProperty("action").GetString() == "MadeEffective" && e.GetProperty("entityId").GetInt32() == id);

        Assert.Equal(HttpStatusCode.NoContent, (await qa.DeleteAsync("/api/v1/session")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await qa.GetAsync("/api/v1/audit")).StatusCode);
    }
}
