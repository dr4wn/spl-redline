using System.Data;
using Dapper;
using SplRedline.Core.Spl;
using Microsoft.Data.SqlClient;

namespace SplRedline.Core.Import;

public sealed record ImportResult(int ImportJobId, int ProductId, IReadOnlyList<int> ImportedVersions, IReadOnlyList<int> SkippedVersions);

// imports every archived SPL version of one setid, skipping versions already in the database
public sealed class LabelImporter(ISplSource source, string connectionString)
{
    public async Task<ImportResult> ImportAsync(Guid setId, string userId, CancellationToken ct = default)
    {
        await using var db = new SqlConnection(connectionString);
        await db.OpenAsync(ct);

        var jobId = await db.QuerySingleAsync<int>("dbo.usp_ImportJob_Start",
            new { SetId = setId, UserId = userId }, commandType: CommandType.StoredProcedure);
        var imported = new List<int>();
        try
        {
            var history = await source.GetHistoryAsync(setId, ct);
            var existing = (await db.QueryAsync<int>("dbo.usp_LabelVersion_ListSplVersions",
                new { SetId = setId }, commandType: CommandType.StoredProcedure)).ToHashSet();
            var todo = history.Versions.Where(v => !existing.Contains(v)).Order().ToList();

            int? productId = null;
            SplDocument? newest = null;
            foreach (var version in todo)
            {
                var doc = SplParser.Parse(await source.GetVersionXmlAsync(setId, version, ct));
                if (doc.SetId != setId || doc.Version != version)
                    throw new InvalidDataException($"Requested {setId} v{version}, document is {doc.SetId} v{doc.Version}.");

                productId ??= await UpsertProductAsync(db, setId, history.Title, doc.Labeler, userId);
                await db.ExecuteAsync("dbo.usp_LabelVersion_Import", new
                {
                    ProductId = productId,
                    SplVersion = version,
                    SplDocumentId = doc.DocumentId,
                    EffectiveDate = doc.EffectiveDate?.ToDateTime(TimeOnly.MinValue),
                    ContentHash = ContentHash.Compute(doc.Sections),
                    Sections = SectionTable(doc.Sections).AsTableValuedParameter("dbo.SectionList"),
                    UserId = userId,
                }, commandType: CommandType.StoredProcedure);
                imported.Add(version);
                newest = doc;
            }

            if (newest is not null && newest.Version == history.Versions.Max())
            {
                await UpsertProductAsync(db, setId, history.Title, newest.Labeler, userId);
                await db.ExecuteAsync("dbo.usp_Product_SetNdcs", new
                {
                    ProductId = productId,
                    Ndcs = NdcTable(newest.Ndcs).AsTableValuedParameter("dbo.NdcList"),
                }, commandType: CommandType.StoredProcedure);
            }

            // runs every time so versions imported before this column existed get backfilled
            if (history.PublishedDates.Count > 0)
                await db.ExecuteAsync("dbo.usp_LabelVersion_SetPublishedDates", new
                {
                    SetId = setId,
                    Dates = DateTable(history.PublishedDates).AsTableValuedParameter("dbo.VersionDateList"),
                }, commandType: CommandType.StoredProcedure);

            await FinishAsync(db, jobId, "Succeeded", imported.Count, null);
            return new ImportResult(jobId, productId ?? 0, imported, existing.Order().ToList());
        }
        catch (Exception ex)
        {
            // record failure, versions imported so far stay committed
            await FinishAsync(db, jobId, "Failed", imported.Count, ex.Message);
            throw;
        }
    }

    static Task<int> UpsertProductAsync(SqlConnection db, Guid setId, string title, string? labeler, string userId) =>
        db.QuerySingleAsync<int>("dbo.usp_Product_Upsert",
            new { SetId = setId, Title = title, Labeler = labeler, UserId = userId }, commandType: CommandType.StoredProcedure);

    static Task FinishAsync(SqlConnection db, int jobId, string status, int count, string? error) =>
        db.ExecuteAsync("dbo.usp_ImportJob_Finish",
            new { ImportJobId = jobId, Status = status, VersionsImported = count, Error = error }, commandType: CommandType.StoredProcedure);

    static DataTable SectionTable(IEnumerable<SplSection> sections)
    {
        var t = new DataTable();
        t.Columns.Add("Ordinal", typeof(int));
        t.Columns.Add("ParentOrdinal", typeof(int));
        t.Columns.Add("LoincCode", typeof(string));
        t.Columns.Add("LoincDisplayName", typeof(string));
        t.Columns.Add("SectionKey", typeof(string));
        t.Columns.Add("Title", typeof(string));
        t.Columns.Add("ContentText", typeof(string));
        t.Columns.Add("ContentXml", typeof(string));
        t.Columns.Add("SplSectionId", typeof(Guid));
        foreach (var s in sections)
            t.Rows.Add(s.Ordinal, (object?)s.ParentOrdinal ?? DBNull.Value, s.LoincCode, s.LoincDisplayName,
                s.SectionKey, s.Title, s.ContentText, s.ContentXml, (object?)s.SplSectionId ?? DBNull.Value);
        return t;
    }

    static DataTable DateTable(IReadOnlyDictionary<int, DateOnly> dates)
    {
        var t = new DataTable();
        t.Columns.Add("SplVersion", typeof(int));
        t.Columns.Add("PublishedDate", typeof(DateTime));
        foreach (var (version, date) in dates)
            t.Rows.Add(version, date.ToDateTime(TimeOnly.MinValue));
        return t;
    }

    static DataTable NdcTable(IEnumerable<SplNdc> ndcs)
    {
        var t = new DataTable();
        t.Columns.Add("Ndc", typeof(string));
        t.Columns.Add("ProprietaryName", typeof(string));
        foreach (var n in ndcs)
            t.Rows.Add(n.Ndc, n.ProprietaryName);
        return t;
    }
}
