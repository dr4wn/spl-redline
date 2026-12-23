using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using SplRedline.Core.Evidence;

namespace SplRedline.Tests;

public class EvidenceArchiveTests
{
    [Fact]
    public void Bundle_is_deterministic_and_verifies_review_rounds_offline()
    {
        var document = Document();
        var first = EvidenceArchive.Create(document);
        var second = EvidenceArchive.Create(document);

        Assert.Equal(first, second);
        var result = EvidenceArchive.Verify(new MemoryStream(first));
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
        Assert.Equal(6, result.Checks.Count);
        Assert.True(result.Document!.Signatures[1].MatchesTargetContent);
        Assert.False(result.Document.Signatures[1].IsCurrentReviewRound);
        Assert.True(result.Document.Signatures[3].MatchesTargetContent);
        Assert.True(result.Document.Signatures[3].IsCurrentReviewRound);

        var html = Encoding.UTF8.GetString(Entry(first, EvidenceArchive.HtmlName));
        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Example &lt;script&gt;alert(1)&lt;/script&gt;", html);
        Assert.Contains("historical", html);
    }

    [Fact]
    public void Altered_html_fails_even_when_an_attacker_rebuilds_the_unsigned_manifest()
    {
        var changed = Rewrite(EvidenceArchive.Create(Document()), files =>
        {
            files[EvidenceArchive.HtmlName] = [.. files[EvidenceArchive.HtmlName], .. Encoding.UTF8.GetBytes("<!-- changed -->")];
            files[EvidenceArchive.ManifestName] = Manifest(files[EvidenceArchive.JsonName], files[EvidenceArchive.HtmlName]);
        });

        var result = EvidenceArchive.Verify(new MemoryStream(changed));
        Assert.False(result.Success);
        Assert.DoesNotContain(result.Errors, e => e.Contains("SHA256SUMS", StringComparison.Ordinal));
        Assert.Contains(result.Errors, e => e.Contains("deterministic rendering", StringComparison.Ordinal));
    }

    [Fact]
    public void Unsupported_schema_and_malformed_archive_are_rejected()
    {
        var unsupported = EvidenceArchive.Create(Document() with { FormatVersion = 99 });
        Assert.Contains(EvidenceArchive.Verify(new MemoryStream(unsupported)).Errors,
            e => e.Contains("Unsupported evidence format", StringComparison.Ordinal));

        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("../evidence.json").Open());
            writer.Write("{}");
        }
        Assert.Contains(EvidenceArchive.Verify(new MemoryStream(output.ToArray())).Errors,
            e => e.Contains("exactly", StringComparison.Ordinal));
    }

    static EvidenceDocument Document()
    {
        var baselineSections = new[]
        {
            new EvidenceSection(10, null, null, 1, "34068-7", "DOSAGE", "34068-7", "2 DOSAGE",
                "Take 5 mg.", "<paragraph>Take 5 mg.</paragraph>", true),
        };
        var targetSections = new[]
        {
            new EvidenceSection(20, null, null, 1, "34068-7", "DOSAGE", "34068-7", "2 DOSAGE",
                "Take 10 mg.", "<paragraph>Take 10 mg.</paragraph>", true),
        };
        var baselineHash = EvidenceDocumentFactory.Hash(baselineSections);
        var targetHash = EvidenceDocumentFactory.Hash(targetSections);
        return new EvidenceDocument(
            EvidenceFormat.Name,
            EvidenceFormat.Version,
            EvidenceFormat.Notice,
            EvidenceFormat.VerificationScope,
            "0.1.0",
            new EvidenceProduct(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Example <script>alert(1)</script>", "Labeler"),
            new EvidenceChange(7, 200, "Dose correction", "Labeler notice", "Effective", true, true,
                "author", "Ana Author", "2026-12-20T10:00:00.000Z", "2026-12-21T10:00:00.000Z"),
            new EvidenceVersion(100, 4, "Superseded", "2026-01-01", "2026-01-02", baselineHash, baselineHash, true, baselineSections),
            new EvidenceVersion(200, null, "Effective", "2026-12-21", null, targetHash, targetHash, true, targetSections),
            [
                new(1, "author", "Ana Author", "Authored", targetHash, "2026-12-20T11:00:00.000Z", true, true, false),
                new(2, "reviewer", "Rui Reviewer", "Reviewed", targetHash, "2026-12-20T12:00:00.000Z", true, true, false),
                new(3, "author", "Ana Author", "Authored", targetHash, "2026-12-20T13:00:00.000Z", true, true, true),
                new(4, "reviewer", "Rui Reviewer", "Reviewed", targetHash, "2026-12-20T14:00:00.000Z", true, true, true),
                new(5, "qa", "Quinn QA", "Approved", targetHash, "2026-12-20T15:00:00.000Z", true, true, true),
            ],
            [
                new(1, null, "Draft", "author", "Ana Author", "Dose correction", "2026-12-20T10:00:00.000Z", true),
                new(2, "Draft", "InReview", "author", "Ana Author", null, "2026-12-20T11:00:00.000Z", true),
                new(3, "InReview", "Draft", "qa", "Quinn QA", "Clarify source", "2026-12-20T12:30:00.000Z", true),
                new(4, "Draft", "InReview", "author", "Ana Author", null, "2026-12-20T13:00:00.000Z", true),
                new(5, "InReview", "Approved", "qa", "Quinn QA", null, "2026-12-20T15:00:00.000Z", true),
                new(6, "Approved", "Effective", "qa", "Quinn QA", null, "2026-12-21T10:00:00.000Z", true),
            ],
            [
                new(1, "2026-12-20T10:00:00.000Z", "author", "Ana Author", "DraftCreated", "Dose correction", true),
                new(2, "2026-12-21T10:00:00.000Z", "qa", "Quinn QA", "MadeEffective", "effective 2026-12-21", true),
            ]);
    }

    static byte[] Entry(byte[] archive, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read);
        using var input = zip.GetEntry(name)!.Open();
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    static byte[] Rewrite(byte[] archive, Action<Dictionary<string, byte[]>> change)
    {
        Dictionary<string, byte[]> files;
        using (var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read))
            files = zip.Entries.ToDictionary(e => e.FullName, e =>
            {
                using var input = e.Open();
                using var output = new MemoryStream();
                input.CopyTo(output);
                return output.ToArray();
            });
        change(files);
        using var result = new MemoryStream();
        using (var zip = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, value) in files)
            {
                using var output = zip.CreateEntry(name).Open();
                output.Write(value);
            }
        return result.ToArray();
    }

    static byte[] Manifest(byte[] json, byte[] html) => Encoding.UTF8.GetBytes(
        $"{Sha(json)}  {EvidenceArchive.JsonName}\n{Sha(html)}  {EvidenceArchive.HtmlName}\n");

    static string Sha(byte[] value) => Convert.ToHexString(SHA256.HashData(value)).ToLowerInvariant();
}
