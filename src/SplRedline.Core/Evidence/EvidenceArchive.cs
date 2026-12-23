using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SplRedline.Core.Evidence;

public sealed record EvidenceVerificationResult(
    bool Success,
    EvidenceDocument? Document,
    IReadOnlyList<string> Checks,
    IReadOnlyList<string> Errors);

public static class EvidenceArchive
{
    public const string JsonName = "evidence.json";
    public const string HtmlName = "evidence.html";
    public const string ManifestName = "SHA256SUMS";
    const long MaxArchiveBytes = 64L * 1024 * 1024;
    const long MaxPayloadBytes = 48L * 1024 * 1024;
    static readonly DateTimeOffset ZipTimestamp = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
    static readonly string[] RequiredEntries = [JsonName, HtmlName, ManifestName];
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static byte[] Create(EvidenceDocument document)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(document, Json);
        var html = EvidenceHtml.Render(document);
        if (json.LongLength > MaxPayloadBytes || html.LongLength > MaxPayloadBytes)
            throw new InvalidDataException("Evidence payload is too large.");
        var manifest = Manifest(json, html);

        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8))
        {
            Add(zip, JsonName, json);
            Add(zip, HtmlName, html);
            Add(zip, ManifestName, manifest);
        }
        if (output.Length > MaxArchiveBytes)
            throw new InvalidDataException("Evidence archive is too large.");
        return output.ToArray();
    }

    public static EvidenceVerificationResult Verify(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return Failed($"File not found: {path}");
            if (info.Length > MaxArchiveBytes) return Failed("Archive exceeds the 64 MiB safety limit.");
            using var stream = info.OpenRead();
            return Verify(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Failed(ex.Message);
        }
    }

    public static EvidenceVerificationResult Verify(Stream stream)
    {
        var checks = new List<string>();
        var errors = new List<string>();
        EvidenceDocument? document = null;
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true, Encoding.UTF8);
            var names = zip.Entries.Select(e => e.FullName).ToArray();
            if (names.Length != RequiredEntries.Length || names.Distinct(StringComparer.Ordinal).Count() != names.Length
                || !names.Order(StringComparer.Ordinal).SequenceEqual(RequiredEntries.Order(StringComparer.Ordinal), StringComparer.Ordinal))
                return Failed("Archive must contain exactly evidence.json, evidence.html, and SHA256SUMS.");
            if (zip.Entries.Any(e => e.FullName != e.Name))
                return Failed("Archive entries must not contain paths.");

            var json = Read(zip.GetEntry(JsonName)!, MaxPayloadBytes);
            var html = Read(zip.GetEntry(HtmlName)!, MaxPayloadBytes);
            var manifest = Read(zip.GetEntry(ManifestName)!, 4096);
            if (!manifest.AsSpan().SequenceEqual(Manifest(json, html)))
                errors.Add("SHA256SUMS does not match evidence.json and evidence.html.");
            else
                checks.Add("SHA-256 manifest matches both payloads.");

            try
            {
                document = JsonSerializer.Deserialize<EvidenceDocument>(json, Json);
            }
            catch (JsonException ex)
            {
                errors.Add($"evidence.json is invalid: {ex.Message}");
            }
            if (document is null)
            {
                errors.Add("evidence.json did not contain an evidence document.");
                return Result(document, checks, errors);
            }

            var canonical = JsonSerializer.SerializeToUtf8Bytes(document, Json);
            if (!canonical.AsSpan().SequenceEqual(json))
                errors.Add("evidence.json is not in the canonical v1 serialization.");
            else
                checks.Add("JSON is canonical and uses the supported schema.");

            Validate(document, checks, errors);
            var expectedHtml = EvidenceHtml.Render(document);
            if (!expectedHtml.AsSpan().SequenceEqual(html))
                errors.Add("evidence.html is not the deterministic rendering of evidence.json.");
            else
                checks.Add("Printable HTML matches the JSON snapshot.");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException
            or ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            errors.Add($"Archive is invalid: {ex.Message}");
        }
        return Result(document, checks, errors);
    }

    static void Validate(EvidenceDocument d, List<string> checks, List<string> errors)
    {
        if (d.Format != EvidenceFormat.Name || d.FormatVersion != EvidenceFormat.Version)
        {
            errors.Add($"Unsupported evidence format '{d.Format}' version {d.FormatVersion}.");
            return;
        }
        if (d.Notice != EvidenceFormat.Notice || d.VerificationScope != EvidenceFormat.VerificationScope)
            errors.Add("Required portfolio and verification-scope notices are missing or changed.");
        if (d.Product is null || d.Change is null || d.Baseline is null || d.Target is null
            || d.Signatures is null || d.Transitions is null || d.AuditEvents is null)
        {
            errors.Add("Evidence document is missing required objects or arrays.");
            return;
        }
        if (d.Baseline.Sections is null || d.Target.Sections is null
            || d.Baseline.Sections.Any(s => s is null) || d.Target.Sections.Any(s => s is null)
            || d.Signatures.Any(s => s is null) || d.Transitions.Any(t => t is null) || d.AuditEvents.Any(a => a is null))
        {
            errors.Add("Evidence arrays contain missing records.");
            return;
        }
        if (d.Change.LabelVersionId != d.Target.LabelVersionId || d.Baseline.LabelVersionId == d.Target.LabelVersionId)
            errors.Add("Change, baseline, and target identifiers are inconsistent.");
        if (d.Change.Status != d.Target.Status || d.Change.Status is not ("Effective" or "Superseded" or "Rejected"))
            errors.Add("Evidence must describe a closed Effective, Superseded, or Rejected change.");
        if (d.Product.SetId == Guid.Empty || string.IsNullOrWhiteSpace(d.Product.Title)
            || d.Change.ChangeRequestId <= 0 || d.Change.LabelVersionId <= 0
            || string.IsNullOrWhiteSpace(d.Change.Title) || string.IsNullOrWhiteSpace(d.Change.Justification)
            || !Utc(d.Change.CreatedUtc) || !Utc(d.Change.ClosedUtc))
            errors.Add("Product or change metadata is malformed.");

        ValidateVersion("baseline", d.Baseline, checks, errors);
        ValidateVersion("target", d.Target, checks, errors);
        ValidateOrder("signature", d.Signatures.Select(s => s.SignatureId), errors);
        ValidateOrder("transition", d.Transitions.Select(t => t.WorkflowTransitionId), errors);
        ValidateOrder("audit", d.AuditEvents.Select(a => a.AuditEventId), errors);

        var targetHash = EvidenceDocumentFactory.Hash(d.Target.Sections);
        var latestAuthored = d.Signatures.Where(s => s.Meaning == "Authored").Select(s => (long?)s.SignatureId).Max();
        foreach (var signature in d.Signatures)
        {
            if (signature.SignatureId <= 0 || signature.Meaning is not ("Authored" or "Reviewed" or "Approved")
                || string.IsNullOrWhiteSpace(signature.UserId) || string.IsNullOrWhiteSpace(signature.UserDisplayName)
                || !Utc(signature.SignedUtc))
                errors.Add($"Signature {signature.SignatureId} has malformed metadata.");
            if (!ValidHash(signature.ContentHash)) errors.Add($"Signature {signature.SignatureId} has a malformed content hash.");
            var matches = string.Equals(signature.ContentHash, targetHash, StringComparison.OrdinalIgnoreCase);
            var currentRound = latestAuthored is not null
                && (signature.Meaning == "Authored" ? signature.SignatureId == latestAuthored : signature.SignatureId > latestAuthored);
            if (matches != signature.MatchesTargetContent || currentRound != signature.IsCurrentReviewRound)
                errors.Add($"Signature {signature.SignatureId} has inconsistent content or review-round flags.");
        }
        if (d.Change.Status is "Effective" or "Superseded")
        {
            if (!d.Signatures.Any(s => s.Meaning == "Authored" && s.IsCurrentReviewRound && s.MatchesTargetContent))
                errors.Add("Final evidence has no current authored signature for the target content.");
            if (!d.Signatures.Any(s => s.Meaning == "Approved" && s.IsCurrentReviewRound && s.MatchesTargetContent))
                errors.Add("Final evidence has no current approval signature for the target content.");
            if (d.Change.RequiresReview && !d.Signatures.Any(s => s.Meaning == "Reviewed" && s.IsCurrentReviewRound && s.MatchesTargetContent))
                errors.Add("Final evidence requires but lacks a current reviewer signature for the target content.");
        }
        if (!errors.Any(e => e.Contains("Signature", StringComparison.Ordinal) || e.Contains("signature", StringComparison.Ordinal)))
            checks.Add("Signature content matches and review-round eligibility are internally consistent.");
        if (d.Transitions.Any(t => t.WorkflowTransitionId <= 0 || string.IsNullOrWhiteSpace(t.ToStatus)
            || string.IsNullOrWhiteSpace(t.UserId) || string.IsNullOrWhiteSpace(t.UserName) || !Utc(t.OccurredUtc)))
            errors.Add("Workflow transition metadata is malformed.");
        if (d.AuditEvents.Any(a => a.AuditEventId <= 0 || string.IsNullOrWhiteSpace(a.Action)
            || string.IsNullOrWhiteSpace(a.UserId) || string.IsNullOrWhiteSpace(a.UserName) || !Utc(a.OccurredUtc)))
            errors.Add("Audit event metadata is malformed.");
    }

    static void ValidateVersion(string name, EvidenceVersion version, List<string> checks, List<string> errors)
    {
        if (version.Sections is null || version.Sections.Length == 0)
        {
            errors.Add($"The {name} has no sections.");
            return;
        }
        var ordinals = version.Sections.Select(s => s.Ordinal).ToArray();
        if (!ordinals.SequenceEqual(ordinals.Order()) || ordinals.Distinct().Count() != ordinals.Length)
            errors.Add($"The {name} sections are not in unique ordinal order.");
        if (version.Sections.Select(s => s.LabelSectionId).Distinct().Count() != version.Sections.Length)
            errors.Add($"The {name} contains duplicate section IDs.");
        if (version.LabelVersionId <= 0 || string.IsNullOrWhiteSpace(version.Status)
            || !Date(version.EffectiveDate) || !Date(version.PublishedDate)
            || version.Sections.Any(s => s.LabelSectionId <= 0 || s.Ordinal <= 0
                || string.IsNullOrWhiteSpace(s.LoincCode) || string.IsNullOrWhiteSpace(s.SectionKey)
                || s.Title is null || s.ContentText is null || s.ContentXml is null))
            errors.Add($"The {name} contains malformed version or section metadata.");
        var sectionsById = version.Sections.GroupBy(s => s.LabelSectionId).ToDictionary(g => g.Key, g => g.First());
        if (version.Sections.Any(s => (s.ParentSectionId is null) != (s.ParentOrdinal is null)
            || s.ParentSectionId is int parentId
            && (!sectionsById.TryGetValue(parentId, out var parent) || s.ParentOrdinal != parent.Ordinal)))
            errors.Add($"The {name} section hierarchy is inconsistent.");
        var calculated = EvidenceDocumentFactory.Hash(version.Sections);
        if (!ValidHash(version.StoredContentHash) || !ValidHash(version.CalculatedContentHash))
            errors.Add($"The {name} contains a malformed content hash.");
        if (!string.Equals(calculated, version.CalculatedContentHash, StringComparison.OrdinalIgnoreCase))
            errors.Add($"The {name} calculated content hash does not match its section bytes.");
        var storedMatches = string.Equals(calculated, version.StoredContentHash, StringComparison.OrdinalIgnoreCase);
        if (storedMatches != version.StoredHashMatches)
            errors.Add($"The {name} stored-hash flag is inconsistent.");
        if (!storedMatches)
            errors.Add($"The {name} stored content hash does not match its section bytes.");
        if (!errors.Any(e => e.StartsWith($"The {name}", StringComparison.Ordinal)))
            checks.Add($"The {name} section bytes reproduce the stored content hash.");
    }

    static void ValidateOrder(string name, IEnumerable<long> ids, List<string> errors)
    {
        var values = ids.ToArray();
        if (!values.SequenceEqual(values.Order()) || values.Distinct().Count() != values.Length)
            errors.Add($"The {name} records are not in unique ID order.");
    }

    static bool ValidHash(string? value)
    {
        if (value is not { Length: 64 }) return false;
        try { return Convert.FromHexString(value).Length == 32; }
        catch (FormatException) { return false; }
    }

    static bool Utc(string? value) => DateTime.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
        System.Globalization.CultureInfo.InvariantCulture,
        System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
        out _);

    static bool Date(string? value) => value is null || DateOnly.TryParseExact(value, "yyyy-MM-dd",
        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _);

    static byte[] Manifest(byte[] json, byte[] html) => Encoding.UTF8.GetBytes(
        $"{Sha(json)}  {JsonName}\n{Sha(html)}  {HtmlName}\n");

    static string Sha(byte[] value) => Convert.ToHexString(SHA256.HashData(value)).ToLowerInvariant();

    static void Add(ZipArchive zip, string name, byte[] content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = ZipTimestamp;
        entry.ExternalAttributes = 0;
        using var output = entry.Open();
        output.Write(content);
    }

    static byte[] Read(ZipArchiveEntry entry, long limit)
    {
        if (entry.Length < 0 || entry.Length > limit)
            throw new InvalidDataException($"{entry.FullName} exceeds its safety limit.");
        using var input = entry.Open();
        using var output = new MemoryStream((int)entry.Length);
        var buffer = new byte[81920];
        for (var read = input.Read(buffer, 0, buffer.Length); read > 0; read = input.Read(buffer, 0, buffer.Length))
        {
            if (output.Length + read > limit)
                throw new InvalidDataException($"{entry.FullName} exceeds its safety limit.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    static EvidenceVerificationResult Result(EvidenceDocument? document, List<string> checks, List<string> errors) =>
        new(errors.Count == 0, document, checks, errors);

    static EvidenceVerificationResult Failed(string error) =>
        new(false, null, [], [error]);
}
