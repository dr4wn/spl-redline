using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using SplRedline.Core.Auth;
using SplRedline.Core.Data;
using SplRedline.Core.Evidence;
using SplRedline.Core.Import;
using SplRedline.Core.Workflow;

namespace SplRedline.Tests;

public class EvidenceStoreTests(SqlServerFixture sql) : IClassFixture<SqlServerFixture>, IDisposable
{
    readonly ServiceProvider _services = Services(sql.AppCs);

    static ServiceProvider Services(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSplRedlineIdentity(connectionString);
        return services.BuildServiceProvider();
    }

    async Task<string> User(params string[] roles)
    {
        var users = _services.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser { UserName = $"e{Guid.NewGuid():N}"[..16], DisplayName = string.Join("+", roles) };
        Assert.True((await users.CreateAsync(user, $"Aa1-{Guid.NewGuid():N}")).Succeeded);
        foreach (var role in roles) Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
        return user.UserId;
    }

    static async Task<int> Status(Func<Task> action)
    {
        var error = await Assert.ThrowsAsync<WorkflowException>(action);
        return error.Status;
    }

    [Fact]
    public async Task Closed_change_exports_every_event_and_distinguishes_review_rounds()
    {
        var setId = Guid.NewGuid();
        var read = new LabelReadStore(sql.AppCs);
        var flow = new WorkflowStore(sql.AppCs);
        var evidence = new EvidenceStore(sql.AppCs);
        await new LabelImporter(new FixtureSource(35) { SetId = setId }, sql.AppCs).ImportAsync(setId, "test");
        var (author, reviewer, qa) = (await User(Roles.Author), await User(Roles.Reviewer), await User(Roles.QAApprover));

        var draft = await flow.CreateDraftAsync(setId, author, "Dose correction", "Labeler notice 2026-12");
        var section = (await read.GetVersionAsync(draft))!.Sections.First(s => s.IsHighRisk && s.ContentXml.Contains(" mg"));
        var changed = ReplaceFirst(section.ContentXml, " mg", "0 mg");
        await flow.UpdateSectionAsync(draft, section.LabelSectionId, changed, (await flow.GetAsync(draft))!.Header.CurrentHash, author);
        await flow.SubmitAsync(draft, author, (await flow.GetAsync(draft))!.Header.CurrentHash);
        await flow.SignReviewAsync(draft, reviewer, (await flow.GetAsync(draft))!.Header.CurrentHash);
        await flow.SendBackAsync(draft, qa, "Cite the source");
        await flow.SubmitAsync(draft, author, (await flow.GetAsync(draft))!.Header.CurrentHash);
        await flow.SignReviewAsync(draft, reviewer, (await flow.GetAsync(draft))!.Header.CurrentHash);
        await flow.ApproveAsync(draft, qa, (await flow.GetAsync(draft))!.Header.CurrentHash);

        Assert.Equal(403, await Status(() => evidence.GetAsync(draft, author)));
        Assert.Equal(409, await Status(() => evidence.GetAsync(draft, qa)));
        await flow.MakeEffectiveAsync(draft, qa, new DateOnly(2026, 12, 23));

        await using (var admin = new SqlConnection(sql.AdminCs))
        {
            await admin.ExecuteAsync("""
                INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
                SELECT TOP (501) 'system:test', 'LabelVersion', @draft, 'EvidenceProbe', CONVERT(nvarchar(20), ROW_NUMBER() OVER (ORDER BY a.object_id, b.object_id))
                FROM sys.all_objects a CROSS JOIN sys.all_objects b;
                """, new { draft });
        }

        var before = await LedgerCounts(draft);
        var document = await evidence.GetAsync(draft, qa);
        var after = await LedgerCounts(draft);
        Assert.Equal(before, after);
        Assert.True(document.AuditEvents.Length > 500);
        Assert.All(document.AuditEvents, e => Assert.True(e.Action != "EvidenceProbe" || e.UserId == "system:test"));

        var reviews = document.Signatures.Where(s => s.Meaning == "Reviewed").ToArray();
        Assert.Equal(2, reviews.Length);
        Assert.All(reviews, r => Assert.True(r.MatchesTargetContent));
        Assert.False(reviews[0].IsCurrentReviewRound);
        Assert.True(reviews[1].IsCurrentReviewRound);
        Assert.True(document.Target.StoredHashMatches);
        Assert.True(document.Baseline.StoredHashMatches);

        var verification = EvidenceArchive.Verify(new MemoryStream(EvidenceArchive.Create(document)));
        Assert.True(verification.Success, string.Join(Environment.NewLine, verification.Errors));
    }

    async Task<(int Signatures, int AuditEvents)> LedgerCounts(int labelVersionId)
    {
        await using var admin = new SqlConnection(sql.AdminCs);
        using var rows = await admin.QueryMultipleAsync("""
            SELECT COUNT(*) FROM dbo.Signature WHERE LabelVersionId = @labelVersionId;
            SELECT COUNT(*) FROM dbo.AuditEvent WHERE EntityType = 'LabelVersion' AND EntityId = @labelVersionId;
            """, new { labelVersionId });
        return (await rows.ReadSingleAsync<int>(), await rows.ReadSingleAsync<int>());
    }

    static string ReplaceFirst(string value, string find, string replacement)
    {
        var index = value.IndexOf(find, StringComparison.Ordinal);
        Assert.True(index >= 0);
        return value[..index] + replacement + value[(index + find.Length)..];
    }

    public void Dispose() => _services.Dispose();
}
