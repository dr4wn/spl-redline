using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using SplRedline.Core.Auth;
using SplRedline.Core.Data;
using SplRedline.Core.Import;
using SplRedline.Core.Simulation;
using SplRedline.Core.Workflow;

namespace SplRedline.Tests;

public class SimulationTests(SqlServerFixture sql) : IClassFixture<SqlServerFixture>, IDisposable
{
    readonly ServiceProvider _sp = Services(sql.AppCs);

    static ServiceProvider Services(string appCs)
    {
        var s = new ServiceCollection();
        s.AddLogging();
        s.AddSplRedlineIdentity(appCs);
        return s.BuildServiceProvider();
    }

    [Fact]
    public async Task Simulated_reviewers_drive_the_workflow_and_everything_they_touch_is_flagged()
    {
        // The simulator mixes each set ID into the seed. With seed 3 these exercise refusals, send-backs and approval.
        Guid[] products =
        [
            new("00000008-0000-0000-0000-000000000000"),
            new("00000011-0000-0000-0000-000000000000"),
            new("00000016-0000-0000-0000-000000000000")
        ];
        foreach (var setId in products)
            await new LabelImporter(new FixtureSource(35) { SetId = setId }, sql.AppCs).ImportAsync(setId, "test");

        var sim = new WorkflowSimulator(sql.AppCs, _sp.GetRequiredService<UserManager<AppUser>>());
        var r = await sim.RunAsync(products, new SimulationOptions(Seed: 3, CyclesPerProduct: 4, Parallelism: 3));

        Assert.Empty(r.Unexpected);
        Assert.True(r.Changes >= products.Length, $"{r.Changes} changes");
        Assert.True(r.SendBacks > 0 && r.MadeEffective > 0, $"sent back {r.SendBacks}, effective {r.MadeEffective}");
        Assert.True(r.RefusedAsExpected > 0, "no rule probe ran");

        var read = new LabelReadStore(sql.AppCs);
        var flow = new WorkflowStore(sql.AppCs);
        foreach (var setId in products)
        {
            var versions = (await read.ListVersionsAsync(setId))!;
            Assert.All(versions, v => Assert.Equal(v.SplVersion is null, v.IsSynthetic));
            foreach (var change in versions.Where(v => v.IsSynthetic))
            {
                var detail = (await read.GetVersionAsync(change.LabelVersionId))!;
                Assert.True(detail.Header.IsSynthetic);
                Assert.Contains(detail.Sections, s => s.ContentText.Contains(WorkflowSimulator.EditMarker));
                // signatures from earlier rounds stop matching after a send-back; the latest of each kind must match what went live
                if (change.Status is "Effective" or "Superseded")
                    Assert.All((await flow.GetAsync(change.LabelVersionId))!.Signatures.GroupBy(s => s.Meaning),
                        g => Assert.True(g.Last().MatchesContent, $"{change.LabelVersionId} {g.Key}"));
            }
        }

        // a second run reuses the synthetic users, and real users are never flagged
        await sim.RunAsync([products[0]], new SimulationOptions(Seed: 4, CyclesPerProduct: 1));
        await using var db = new SqlConnection(sql.AdminCs);
        var flags = (await db.QueryAsync<(string UserName, bool IsSynthetic)>("SELECT UserName, IsSynthetic FROM dbo.AppUser")).ToList();
        Assert.Equal(17, flags.Count(f => f.UserName.StartsWith("sim-")));
        Assert.All(flags, f => Assert.Equal(f.UserName.StartsWith("sim-"), f.IsSynthetic));
    }

    public void Dispose() => _sp.Dispose();
}
