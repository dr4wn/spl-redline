using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace SplRedline.Core.Import;

public sealed record SplHistory(string Title, IReadOnlyList<int> Versions, IReadOnlyDictionary<int, DateOnly> PublishedDates);

public interface ISplSource
{
    Task<SplHistory> GetHistoryAsync(Guid setId, CancellationToken ct);
    Task<string> GetVersionXmlAsync(Guid setId, int version, CancellationToken ct);
}

// DailyMed v2 API. history.json lists only archived versions, numbers are sparse (36, 35, ... 5, 3)
public sealed class DailyMedClient(HttpClient http) : ISplSource
{
    public const string BaseUrl = "https://dailymed.nlm.nih.gov/dailymed/";

    public async Task<SplHistory> GetHistoryAsync(Guid setId, CancellationToken ct)
    {
        var published = new Dictionary<int, DateOnly>();
        string? title = null;
        string? url = $"services/v2/spls/{setId}/history.json?pagesize=100";
        while (url is not null)
        {
            var page = await http.GetFromJsonAsync<HistoryPage>(url, ct)
                ?? throw new InvalidOperationException("Empty history response.");
            title ??= page.Data.Spl.Title;
            foreach (var h in page.Data.History)
                published[h.SplVersion] = DateOnly.ParseExact(h.PublishedDate, "MMM dd, yyyy", CultureInfo.InvariantCulture);
            url = page.Metadata.NextPageUrl is { } next && next != "null" ? next : null;
        }
        return new SplHistory(title ?? setId.ToString(), published.Keys.Order().ToList(), published);
    }

    public async Task<string> GetVersionXmlAsync(Guid setId, int version, CancellationToken ct)
    {
        using var resp = await http.GetAsync($"getFile.cfm?type=zip&setid={setId}&version={version}", ct);
        // missing versions come back as 404 text/html, never trust the extension
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentType?.MediaType != "application/zip")
            throw new InvalidOperationException($"Version {version}: expected application/zip, got {resp.Content.Headers.ContentType}.");

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var entry = zip.Entries.SingleOrDefault(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && !e.FullName.Contains('/'))
            ?? throw new InvalidOperationException($"Version {version}: zip has no single top-level XML file.");
        if (entry.Length > 64 * 1024 * 1024)
            throw new InvalidOperationException($"Version {version}: XML is {entry.Length} bytes, over the 64 MB limit.");
        using var reader = new StreamReader(entry.Open());
        return await reader.ReadToEndAsync(ct);
    }

    sealed record HistoryPage(HistoryData Data, HistoryMetadata Metadata);
    sealed record HistoryData(HistorySpl Spl, List<HistoryEntry> History);
    sealed record HistorySpl(string Title);
    sealed record HistoryEntry(
        [property: JsonPropertyName("spl_version")] int SplVersion,
        [property: JsonPropertyName("published_date")] string PublishedDate);
    sealed record HistoryMetadata([property: JsonPropertyName("next_page_url")] string? NextPageUrl);
}
