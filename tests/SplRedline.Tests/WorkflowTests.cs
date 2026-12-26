using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using SplRedline.Core.Auth;
using SplRedline.Core.Data;
using SplRedline.Core.Import;
using SplRedline.Core.Spl;
using SplRedline.Core.Workflow;

namespace SplRedline.Tests;

public class WorkflowTests(SqlServerFixture sql) : IClassFixture<SqlServerFixture>, IDisposable
{
    readonly ServiceProvider _sp = Services(sql.AppCs);
    WorkflowStore Flow => new(sql.AppCs);
    LabelReadStore Read => new(sql.AppCs);

    static ServiceProvider Services(string appCs)
    {
        var s = new ServiceCollection();
        s.AddLogging();
        s.AddSplRedlineIdentity(appCs);
        return s.BuildServiceProvider();
    }

    async Task<string> User(params string[] roles)
    {
        var users = _sp.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser { UserName = $"w{Guid.NewGuid():N}"[..16], DisplayName = string.Join("+", roles) };
        Assert.True((await users.CreateAsync(user, $"Aa1-{Guid.NewGuid():N}")).Succeeded);
        foreach (var r in roles)
            Assert.True((await users.AddToRoleAsync(user, r)).Succeeded);
        return user.UserId;
    }

    // fresh product per test, Effective = the given fixture version
    async Task<(Guid SetId, int EffectiveId)> Product(params int[] versions)
    {
        var setId = Guid.NewGuid();
        await new LabelImporter(new FixtureSource(versions.Length == 0 ? [35] : versions) { SetId = setId }, sql.AppCs).ImportAsync(setId, "test");
        return (setId, (await Read.ListVersionsAsync(setId))!.Single(v => v.Status == "Effective").LabelVersionId);
    }

    async Task<string> CurrentHash(int id) => (await Flow.GetAsync(id))!.Header.CurrentHash;

    async Task<StoredSection> Section(int versionId, Func<StoredSection, bool> pick) =>
        (await Read.GetVersionAsync(versionId))!.Sections.First(pick);

    static bool IsDescription(StoredSection s) => s.LoincCode == "34089-3" && s.ContentXml.Contains("</paragraph>");
    static bool IsHighRiskWithDose(StoredSection s) => s.IsHighRisk && LabelDiff_DoseCount(s) > 0;
    static int LabelDiff_DoseCount(StoredSection s) => SplRedline.Core.Diff.LabelDiff.DoseValues(s.ContentText).Count;

    async Task Edit(int draftId, string author, Func<StoredSection, bool> pick, Func<string, string> change)
    {
        var s = await Section(draftId, pick);
        await Flow.UpdateSectionAsync(draftId, s.LabelSectionId, change(s.ContentXml), await CurrentHash(draftId), author);
    }

    static string AddSentence(string xml) => ReplaceFirst(xml, "</paragraph>", " Store in a dry place.</paragraph>");
    static string ChangeDose(string xml) => ReplaceFirst(xml, " mg", "0 mg");

    static string ReplaceFirst(string s, string find, string with)
    {
        var i = s.IndexOf(find, StringComparison.Ordinal);
        Assert.True(i >= 0, $"'{find}' not found");
        return s[..i] + with + s[(i + find.Length)..];
    }

    static async Task<int> Status(Func<Task> act)
    {
        var ex = await Assert.ThrowsAsync<WorkflowException>(act);
        return ex.Status;
    }

    [Fact]
    public async Task Sql_hash_matches_import_hash_for_every_fixture_version()
    {
        var (setId, _) = await Product(3, 20, 35, 36);
        foreach (var v in (await Read.ListVersionsAsync(setId))!)
            Assert.True((await Flow.GetAsync(v.LabelVersionId))!.Header.StoredHashMatches, $"v{v.SplVersion}");
    }

    [Fact]
    public async Task High_risk_change_needs_review_then_approval_then_supersedes_effective()
    {
        var (setId, effectiveId) = await Product();
        var (author, reviewer, qa) = (await User(Roles.Author), await User(Roles.Reviewer), await User(Roles.QAApprover));

        var draft = await Flow.CreateDraftAsync(setId, author, "Dose correction", "Labeler notice 2026-12");
        Assert.Equal(await CurrentHash(effectiveId), await CurrentHash(draft));
        await Edit(draft, author, IsHighRiskWithDose, ChangeDose);
        await Flow.SubmitAsync(draft, author, await CurrentHash(draft));

        var hash = await CurrentHash(draft);
        Assert.True((await Flow.GetAsync(draft))!.Header.RequiresReview);
        Assert.Equal(409, await Status(() => Flow.ApproveAsync(draft, qa, hash)));

        await Flow.SignReviewAsync(draft, reviewer, hash);
        Assert.Equal(409, await Status(() => Flow.SignReviewAsync(draft, reviewer, hash)));
        await Flow.ApproveAsync(draft, qa, hash);
        await Flow.MakeEffectiveAsync(draft, qa, new DateOnly(2026, 12, 17));

        var versions = (await Read.ListVersionsAsync(setId))!;
        Assert.Equal("Effective", versions.Single(v => v.LabelVersionId == draft).Status);
        Assert.Equal("Superseded", versions.Single(v => v.LabelVersionId == effectiveId).Status);

        var info = (await Flow.GetAsync(draft))!;
        Assert.Equal(["Authored", "Reviewed", "Approved"], info.Signatures.Select(s => s.Meaning));
        Assert.All(info.Signatures, s => Assert.True(s.MatchesContent));
        Assert.Equal(["Draft", "InReview", "Approved", "Effective"], info.Transitions.Select(t => t.ToStatus));
        Assert.Equal("Dose correction", info.Header.ChangeTitle);
    }

    [Fact]
    public async Task Proc_flags_high_risk_edits_even_when_the_caller_says_no_review()
    {
        var (setId, _) = await Product();
        var author = await User(Roles.Author);
        var draft = await Flow.CreateDraftAsync(setId, author, "Wording", "Why");
        await Edit(draft, author, s => s.IsHighRisk && s.ContentXml.Contains("</paragraph>"), AddSentence);

        await using var db = new SqlConnection(sql.AppCs);
        await db.ExecuteAsync("dbo.usp_LabelVersion_Submit", new
        {
            LabelVersionId = draft, UserId = author, ExpectedHash = Convert.FromHexString(await CurrentHash(draft)), RequiresReview = false,
        }, commandType: System.Data.CommandType.StoredProcedure);
        Assert.True((await Flow.GetAsync(draft))!.Header.RequiresReview);
    }

    [Fact]
    public async Task Low_risk_change_goes_straight_to_qa()
    {
        var (setId, _) = await Product();
        var (author, qa) = (await User(Roles.Author), await User(Roles.QAApprover));

        var draft = await Flow.CreateDraftAsync(setId, author, "Storage wording", "Style update");
        await Edit(draft, author, IsDescription, AddSentence);
        await Flow.SubmitAsync(draft, author, await CurrentHash(draft));

        Assert.False((await Flow.GetAsync(draft))!.Header.RequiresReview);
        Assert.Contains((await Flow.DashboardAsync()).Open, c => c.LabelVersionId == draft && c.Stage == "Approval");
        await Flow.ApproveAsync(draft, qa, await CurrentHash(draft));
    }

    [Fact]
    public async Task Separation_of_duties_is_enforced_in_the_database()
    {
        var (setId, _) = await Product();
        var authorQa = await User(Roles.Author, Roles.QAApprover, Roles.Reviewer);
        var reviewerQa = await User(Roles.Reviewer, Roles.QAApprover);
        var plainReviewer = await User(Roles.Reviewer);

        Assert.Equal(403, await Status(() => Flow.CreateDraftAsync(setId, plainReviewer, "x", "y")));
        var draft = await Flow.CreateDraftAsync(setId, authorQa, "Dose", "Why");
        Assert.Equal(403, await Status(() => Edit(draft, reviewerQa, IsHighRiskWithDose, ChangeDose)));
        await Edit(draft, authorQa, IsHighRiskWithDose, ChangeDose);
        await Flow.SubmitAsync(draft, authorQa, await CurrentHash(draft));
        var hash = await CurrentHash(draft);

        Assert.Equal(403, await Status(() => Flow.SignReviewAsync(draft, authorQa, hash)));
        Assert.Equal(403, await Status(() => Flow.ApproveAsync(draft, authorQa, hash)));
        Assert.Equal(403, await Status(() => Flow.ApproveAsync(draft, plainReviewer, hash)));

        await Flow.SignReviewAsync(draft, reviewerQa, hash);
        Assert.Equal(403, await Status(() => Flow.ApproveAsync(draft, reviewerQa, hash)));
    }

    [Fact]
    public async Task Stale_hash_no_change_and_bad_xml_are_refused()
    {
        var (setId, effectiveId) = await Product();
        var author = await User(Roles.Author);
        var draft = await Flow.CreateDraftAsync(setId, author, "Wording", "Why");
        var opened = await CurrentHash(draft);

        Assert.Equal(422, await Status(() => Flow.SubmitAsync(draft, author, opened)));
        Assert.Equal(409, await Status(() => Flow.CreateDraftAsync(setId, author, "Second", "Why")));

        var section = await Section(draft, IsDescription);
        Assert.Equal(422, await Status(() => Flow.UpdateSectionAsync(draft, section.LabelSectionId, "<paragraph>open", opened, author)));
        Assert.Equal(422, await Status(() => Flow.UpdateSectionAsync(draft, section.LabelSectionId, "<script>x</script>", opened, author)));
        Assert.Equal(404, await Status(async () => await Flow.UpdateSectionAsync(draft, (await Section(effectiveId, IsDescription)).LabelSectionId,
            "<paragraph>x</paragraph>", opened, author)));

        await Flow.UpdateSectionAsync(draft, section.LabelSectionId, AddSentence(section.ContentXml), opened, author);
        Assert.Equal(409, await Status(() => Flow.UpdateSectionAsync(draft, section.LabelSectionId, "<paragraph>x</paragraph>", opened, author)));
        Assert.Equal(409, await Status(() => Flow.SubmitAsync(draft, author, opened)));

        await Flow.RejectAsync(draft, author, "Not needed");
        Assert.Equal("Withdrawn", (await AuditActions(draft)).Last());
        await Flow.CreateDraftAsync(setId, author, "Retry", "Why");
    }

    [Fact]
    public async Task Send_back_starts_a_new_review_round()
    {
        var (setId, _) = await Product();
        var (author, reviewer, qa) = (await User(Roles.Author), await User(Roles.Reviewer), await User(Roles.QAApprover));
        var draft = await Flow.CreateDraftAsync(setId, author, "Dose", "Why");
        async Task<string> Stage() => (await Flow.DashboardAsync()).Open.Single(c => c.LabelVersionId == draft).Stage;
        Assert.Equal("Draft", await Stage());
        await Edit(draft, author, IsHighRiskWithDose, ChangeDose);
        await Flow.SubmitAsync(draft, author, await CurrentHash(draft));
        Assert.Equal("Review", await Stage());
        await Flow.SignReviewAsync(draft, reviewer, await CurrentHash(draft));
        Assert.Equal("Approval", await Stage());

        Assert.Equal(422, await Status(() => Flow.SendBackAsync(draft, qa, " ")));
        await Flow.SendBackAsync(draft, qa, "Cite the labeler notice");
        await Flow.SubmitAsync(draft, author, await CurrentHash(draft));

        // same content, but the review predates this submission
        Assert.Equal("Review", await Stage());
        Assert.Equal(409, await Status(async () => await Flow.ApproveAsync(draft, qa, await CurrentHash(draft))));
        await Flow.SignReviewAsync(draft, reviewer, await CurrentHash(draft));
        await Flow.ApproveAsync(draft, qa, await CurrentHash(draft));
        Assert.Equal("Approved", await Stage());
        await Flow.MakeEffectiveAsync(draft, qa, null);
        var dashboard = await Flow.DashboardAsync();
        Assert.DoesNotContain(dashboard.Open, c => c.LabelVersionId == draft);
        Assert.Contains(dashboard.Recent, e => e.LabelVersionId == draft && e.ActionName == "Made effective");
    }

    [Fact]
    public async Task Import_of_newer_spl_blocks_making_a_stale_change_effective()
    {
        var (setId, _) = await Product(20);
        var (author, qa) = (await User(Roles.Author), await User(Roles.QAApprover));
        var draft = await Flow.CreateDraftAsync(setId, author, "Wording", "Why");
        await Edit(draft, author, s => s.ContentXml.Contains("</paragraph>") && !s.IsHighRisk, AddSentence);
        await Flow.SubmitAsync(draft, author, await CurrentHash(draft));
        await Flow.ApproveAsync(draft, qa, await CurrentHash(draft));

        await new LabelImporter(new FixtureSource(20, 35) { SetId = setId }, sql.AppCs).ImportAsync(setId, "test");
        Assert.Equal(409, await Status(() => Flow.MakeEffectiveAsync(draft, qa, null)));
        await Flow.RejectAsync(draft, qa, "Superseded by SPL v35");
    }

    [Fact]
    public async Task Tampered_content_shows_as_unsigned_and_audit_needs_a_role()
    {
        var (setId, _) = await Product();
        var (author, qa) = (await User(Roles.Author), await User(Roles.QAApprover));
        var draft = await Flow.CreateDraftAsync(setId, author, "Wording", "Why");
        await Edit(draft, author, IsDescription, AddSentence);
        await Flow.SubmitAsync(draft, author, await CurrentHash(draft));
        await Flow.ApproveAsync(draft, qa, await CurrentHash(draft));

        // a dba edits the approved text behind the app's back
        await using (var admin = new SqlConnection(sql.AdminCs))
            await admin.ExecuteAsync("UPDATE dbo.LabelSection SET ContentXml = ContentXml + N'<paragraph>x</paragraph>' WHERE LabelSectionId = @Id",
                new { Id = (await Section(draft, IsDescription)).LabelSectionId });

        var info = (await Flow.GetAsync(draft))!;
        Assert.False(info.Header.StoredHashMatches);
        Assert.All(info.Signatures, s => Assert.False(s.MatchesContent));
        Assert.Equal(409, await Status(() => Flow.MakeEffectiveAsync(draft, qa, null)));

        Assert.Equal(403, await Status(() => Flow.ListAuditAsync(author, null, 50)));
        Assert.Contains((await Flow.ListAuditAsync(qa, null, 500)), a => a.EntityId == draft && a.Action == "Approved");
    }

    async Task<List<string>> AuditActions(int versionId)
    {
        await using var admin = new SqlConnection(sql.AdminCs);
        return (await admin.QueryAsync<string>("SELECT Action FROM dbo.AuditEvent WHERE EntityType = 'LabelVersion' AND EntityId = @versionId ORDER BY AuditEventId",
            new { versionId })).ToList();
    }

    public void Dispose() => _sp.Dispose();
}
