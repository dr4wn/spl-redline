using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;

namespace SplRedline.Core.Data;

public sealed record ProductSummary(Guid SetId, string Title, string? Labeler,
    int? EffectiveVersionId, int? EffectiveSplVersion, DateTime? EffectivePublishedDate, int VersionCount,
    bool EffectiveIsSynthetic, int SyntheticChanges);

public sealed record Ndc(string Code, string ProprietaryName);

public sealed record ProductDetail(Guid SetId, string Title, string? Labeler, IReadOnlyList<Ndc> Ndcs);

public sealed record VersionSummary(int LabelVersionId, int? SplVersion, string Status,
    DateTime? EffectiveDate, DateTime? PublishedDate, string ContentHash, int SectionCount, bool IsSynthetic);

public sealed record VersionHeader(int LabelVersionId, Guid SetId, string ProductTitle, int? SplVersion, string Status,
    DateTime? EffectiveDate, DateTime? PublishedDate, string ContentHash, bool RequiresReview, bool IsSynthetic);

public sealed record StoredSection(int LabelSectionId, int? ParentSectionId, int Ordinal, string LoincCode, string LoincDisplayName,
    string SectionKey, string Title, string ContentText, string ContentXml, bool IsHighRisk)
{
    // spl allows untitled sections (package label, rx-only line); the loinc name stands in
    public string DisplayTitle => Title.Length > 0 ? Title : LoincDisplayName.Length > 0 ? LoincDisplayName : "Untitled section";
}

public sealed record VersionDetail(VersionHeader Header, IReadOnlyList<StoredSection> Sections);

// procs THROW 50404 for missing rows, surfaced here as null
public sealed class LabelReadStore(string connectionString)
{
    const int NotFound = 50404;

    public async Task<IReadOnlyList<ProductSummary>> ListProductsAsync(CancellationToken ct = default)
    {
        await using var db = new SqlConnection(connectionString);
        return (await db.QueryAsync<ProductSummary>(Proc("dbo.usp_Product_List", null, ct))).ToList();
    }

    public Task<ProductDetail?> GetProductAsync(Guid setId, CancellationToken ct = default) =>
        OrNull(async db =>
        {
            using var grid = await db.QueryMultipleAsync(Proc("dbo.usp_Product_Get", new { SetId = setId }, ct));
            var p = await grid.ReadSingleAsync<(Guid SetId, string Title, string? Labeler)>();
            var ndcs = (await grid.ReadAsync<(string Ndc, string ProprietaryName)>()).Select(n => new Ndc(n.Ndc, n.ProprietaryName)).ToList();
            return new ProductDetail(p.SetId, p.Title, p.Labeler, ndcs);
        });

    public Task<IReadOnlyList<VersionSummary>?> ListVersionsAsync(Guid setId, CancellationToken ct = default) =>
        OrNull<IReadOnlyList<VersionSummary>>(async db =>
            (await db.QueryAsync<VersionSummary>(Proc("dbo.usp_LabelVersion_ListByProduct", new { SetId = setId }, ct))).ToList());

    public Task<VersionDetail?> GetVersionAsync(int labelVersionId, CancellationToken ct = default) =>
        OrNull(async db =>
        {
            using var grid = await db.QueryMultipleAsync(Proc("dbo.usp_LabelVersion_Get", new { LabelVersionId = labelVersionId }, ct));
            var header = await grid.ReadSingleAsync<VersionHeader>();
            var sections = (await grid.ReadAsync<StoredSection>()).ToList();
            return new VersionDetail(header, sections);
        });

    async Task<T?> OrNull<T>(Func<SqlConnection, Task<T>> query) where T : class
    {
        await using var db = new SqlConnection(connectionString);
        try { return await query(db); }
        catch (SqlException ex) when (ex.Number == NotFound) { return null; }
    }

    static CommandDefinition Proc(string name, object? args, CancellationToken ct) =>
        new(name, args, commandType: CommandType.StoredProcedure, cancellationToken: ct);
}
