using System.Data;
using Dapper;
using SplRedline.Core.Data;
using SplRedline.Core.Database;
using SplRedline.Core.Import;
using SplRedline.Core.Spl;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace SplRedline.Tests;

public sealed class SqlServerFixture : IAsyncLifetime
{
    // one container for the whole run, one database and app login per fixture: a container per class ran the VM out of memory.
    // ledger tables need SQL Server 2022, amd64 only, runs under Rosetta on Apple Silicon. the testcontainers reaper removes it at exit
    static readonly Lazy<Task<MsSqlContainer>> Shared = new(async () =>
    {
        var container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        await container.StartAsync();
        return container;
    });

    public string AdminCs { get; private set; } = "";
    public string AppCs { get; private set; } = "";

    public async Task InitializeAsync()
    {
        var container = await Shared.Value;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        AdminCs = new SqlConnectionStringBuilder(container.GetConnectionString()) { InitialCatalog = $"splredline_{suffix}" }.ConnectionString;
        var appLogin = $"splredline_app_{suffix}";
        var appPassword = $"Aa1-{Guid.NewGuid():N}";
        Migrator.Run(AdminCs, appLogin, appPassword);
        AppCs = new SqlConnectionStringBuilder(AdminCs) { UserID = appLogin, Password = appPassword }.ConnectionString;
    }

    public Task DisposeAsync() => Task.CompletedTask;
}

sealed class FixtureSource(params int[] versions) : ISplSource
{
    // same documents under another setid, so each test can own a product
    public Guid? SetId { get; init; }

    public Task<SplHistory> GetHistoryAsync(Guid setId, CancellationToken ct) =>
        Task.FromResult(new SplHistory("LISINOPRIL TABLET [ACTAVIS PHARMA, INC.]", versions,
            versions.ToDictionary(v => v, v => new DateOnly(2010, 1, 1).AddDays(v * 100))));

    public Task<string> GetVersionXmlAsync(Guid setId, int version, CancellationToken ct) =>
        Task.FromResult(SetId is { } id
            ? SplParserTests.Fixture(version).Replace(SplParserTests.LisinoprilSetId.ToString(), id.ToString())
            : SplParserTests.Fixture(version));
}

public class ImportIntegrationTests(SqlServerFixture sql) : IClassFixture<SqlServerFixture>
{
    static readonly Guid SetId = SplParserTests.LisinoprilSetId;

    [Fact]
    public async Task Import_out_of_order_keeps_newest_effective_and_is_idempotent()
    {
        var first = await new LabelImporter(new FixtureSource(36), sql.AppCs).ImportAsync(SetId, "test");
        Assert.Equal([36], first.ImportedVersions);

        var second = await new LabelImporter(new FixtureSource(3, 20, 35, 36), sql.AppCs).ImportAsync(SetId, "test");
        Assert.Equal([3, 20, 35], second.ImportedVersions);
        Assert.Equal([36], second.SkippedVersions);

        var third = await new LabelImporter(new FixtureSource(3, 20, 35, 36), sql.AppCs).ImportAsync(SetId, "test");
        Assert.Empty(third.ImportedVersions);

        await using var db = new SqlConnection(sql.AppCs);
        var versions = (await new LabelReadStore(sql.AppCs).ListVersionsAsync(SetId))!;
        Assert.Equal([36, 35, 20, 3], versions.Select(v => v.SplVersion));
        Assert.Equal(["Effective", "Superseded", "Superseded", "Superseded"], versions.Select(v => v.Status));
        // backfilled on every run, including versions imported in the first pass
        Assert.Equal(new DateTime(2010, 1, 1).AddDays(3600), versions[0].PublishedDate);

        var v36 = SplParser.Parse(SplParserTests.Fixture(36));
        Assert.Equal(v36.Sections.Count, versions[0].SectionCount);
        Assert.Equal(Convert.ToHexString(ContentHash.Compute(v36.Sections)), versions[0].ContentHash);

        var dup = await Assert.ThrowsAsync<SqlException>(() => db.ExecuteAsync("dbo.usp_LabelVersion_Import", new
        {
            ProductId = first.ProductId, SplVersion = 36, SplDocumentId = v36.DocumentId, EffectiveDate = (DateTime?)null,
            ContentHash = new byte[32], Sections = OneSection(), UserId = "test",
        }, commandType: CommandType.StoredProcedure));
        Assert.Equal(50409, dup.Number);

        await using var admin = new SqlConnection(sql.AdminCs);
        Assert.Equal(1, await admin.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.LabelVersion v JOIN dbo.Product p ON p.ProductId = v.ProductId WHERE p.SetId = @SetId AND v.StatusId = 4", new { SetId }));
        Assert.Equal(0, await admin.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.LabelSection s JOIN dbo.LabelSection p ON p.LabelSectionId = s.ParentSectionId WHERE p.LabelVersionId <> s.LabelVersionId"));
        Assert.True(await admin.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.LabelSection WHERE ParentSectionId IS NOT NULL") > 0);
        Assert.Equal(3, await admin.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ImportJob WHERE Status = 'Succeeded'"));
    }

    [Fact]
    public async Task App_login_cannot_touch_tables_directly()
    {
        await using var db = new SqlConnection(sql.AppCs);
        var select = await Assert.ThrowsAsync<SqlException>(() => db.QueryAsync("SELECT TOP 1 * FROM dbo.Product"));
        Assert.Equal(229, select.Number); // permission denied
        var insert = await Assert.ThrowsAsync<SqlException>(() => db.ExecuteAsync(
            "INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action) VALUES ('x', 'x', 1, 'x')"));
        Assert.Equal(229, insert.Number);
    }

    [Fact]
    public async Task Ledger_tables_reject_updates_even_for_admin()
    {
        await using var admin = new SqlConnection(sql.AdminCs);
        await admin.ExecuteAsync("INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action) VALUES ('t', 'Test', 1, 'Probe')");
        await Assert.ThrowsAsync<SqlException>(() => admin.ExecuteAsync("UPDATE dbo.AuditEvent SET Action = 'Tampered'"));
        await Assert.ThrowsAsync<SqlException>(() => admin.ExecuteAsync("DELETE dbo.AuditEvent"));
    }

    static SqlMapper.ICustomQueryParameter OneSection()
    {
        var t = new DataTable();
        foreach (var c in new[] { "Ordinal", "ParentOrdinal", "LoincCode", "LoincDisplayName", "SectionKey", "Title", "ContentText", "ContentXml", "SplSectionId" })
            t.Columns.Add(c, c switch { "Ordinal" or "ParentOrdinal" => typeof(int), "SplSectionId" => typeof(Guid), _ => typeof(string) });
        t.Rows.Add(1, DBNull.Value, "34068-7", "DOSAGE", "34068-7", "2 DOSAGE", "x", "x", DBNull.Value);
        return t.AsTableValuedParameter("dbo.SectionList");
    }
}
