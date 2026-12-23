using SplRedline.Core.Spl;

namespace SplRedline.Core.Evidence;

public static class EvidenceFormat
{
    public const string Name = "spl-redline-evidence";
    public const int Version = 1;
    public const string Notice = "Portfolio demonstration only. This bundle is not a validated system record and does not establish regulatory compliance.";
    public const string VerificationScope = "Verification establishes archive integrity and internal content-hash agreement only. It does not prove database origin, signer identity, or audit completeness.";
}

public sealed record EvidenceDocument(
    string Format,
    int FormatVersion,
    string Notice,
    string VerificationScope,
    string ExporterVersion,
    EvidenceProduct Product,
    EvidenceChange Change,
    EvidenceVersion Baseline,
    EvidenceVersion Target,
    EvidenceSignature[] Signatures,
    EvidenceTransition[] Transitions,
    EvidenceAuditEvent[] AuditEvents);

public sealed record EvidenceProduct(Guid SetId, string Title, string? Labeler);

public sealed record EvidenceChange(
    int ChangeRequestId,
    int LabelVersionId,
    string Title,
    string Justification,
    string Status,
    bool RequiresReview,
    bool IsSynthetic,
    string CreatedBy,
    string CreatedByName,
    string CreatedUtc,
    string ClosedUtc);

public sealed record EvidenceVersion(
    int LabelVersionId,
    int? SplVersion,
    string Status,
    string? EffectiveDate,
    string? PublishedDate,
    string StoredContentHash,
    string CalculatedContentHash,
    bool StoredHashMatches,
    EvidenceSection[] Sections);

public sealed record EvidenceSection(
    int LabelSectionId,
    int? ParentSectionId,
    int? ParentOrdinal,
    int Ordinal,
    string LoincCode,
    string LoincDisplayName,
    string SectionKey,
    string Title,
    string ContentText,
    string ContentXml,
    bool IsHighRisk);

public sealed record EvidenceSignature(
    long SignatureId,
    string UserId,
    string UserDisplayName,
    string Meaning,
    string ContentHash,
    string SignedUtc,
    bool IsSynthetic,
    bool MatchesTargetContent,
    bool IsCurrentReviewRound);

public sealed record EvidenceTransition(
    long WorkflowTransitionId,
    string? FromStatus,
    string ToStatus,
    string UserId,
    string UserName,
    string? Reason,
    string OccurredUtc,
    bool IsSynthetic);

public sealed record EvidenceAuditEvent(
    long AuditEventId,
    string OccurredUtc,
    string UserId,
    string UserName,
    string Action,
    string? Detail,
    bool IsSynthetic);

public sealed record EvidenceHeaderRow(
    int ChangeRequestId,
    int LabelVersionId,
    Guid SetId,
    string ProductTitle,
    string? Labeler,
    string Status,
    int? SplVersion,
    DateTime? EffectiveDate,
    DateTime? PublishedDate,
    string StoredContentHash,
    string CalculatedContentHash,
    bool StoredHashMatches,
    bool RequiresReview,
    bool IsSynthetic,
    int BasedOnVersionId,
    string BasedOnStatus,
    int? BasedOnSplVersion,
    DateTime? BasedOnEffectiveDate,
    DateTime? BasedOnPublishedDate,
    string BasedOnStoredContentHash,
    string BasedOnCalculatedContentHash,
    bool BasedOnStoredHashMatches,
    string ChangeTitle,
    string Justification,
    string CreatedBy,
    string CreatedByName,
    DateTime CreatedUtc,
    DateTime ClosedUtc);

public sealed record EvidenceSectionRow(
    int LabelSectionId,
    int? ParentSectionId,
    int? ParentOrdinal,
    int Ordinal,
    string LoincCode,
    string LoincDisplayName,
    string SectionKey,
    string Title,
    string ContentText,
    string ContentXml,
    bool IsHighRisk);

public sealed record EvidenceSignatureRow(
    long SignatureId,
    string UserId,
    string UserDisplayName,
    string Meaning,
    string ContentHash,
    DateTime SignedUtc,
    bool IsSynthetic);

public sealed record EvidenceTransitionRow(
    long WorkflowTransitionId,
    string? FromStatus,
    string ToStatus,
    string UserId,
    string UserName,
    string? Reason,
    DateTime OccurredUtc,
    bool IsSynthetic);

public sealed record EvidenceAuditRow(
    long AuditEventId,
    DateTime OccurredUtc,
    string UserId,
    string UserName,
    string Action,
    string? Detail,
    bool IsSynthetic);

public sealed record EvidenceSnapshot(
    EvidenceHeaderRow Header,
    EvidenceSectionRow[] BaselineSections,
    EvidenceSectionRow[] TargetSections,
    EvidenceSignatureRow[] Signatures,
    EvidenceTransitionRow[] Transitions,
    EvidenceAuditRow[] AuditEvents);

public static class EvidenceDocumentFactory
{
    public static EvidenceDocument Create(EvidenceSnapshot snapshot)
    {
        var h = snapshot.Header;
        var baselineSections = snapshot.BaselineSections.OrderBy(s => s.Ordinal).Select(Section).ToArray();
        var targetSections = snapshot.TargetSections.OrderBy(s => s.Ordinal).Select(Section).ToArray();
        var baselineHash = Hash(baselineSections);
        var targetHash = Hash(targetSections);
        RequireSqlParity("baseline", baselineHash, h.BasedOnCalculatedContentHash, h.BasedOnStoredHashMatches, h.BasedOnStoredContentHash);
        RequireSqlParity("target", targetHash, h.CalculatedContentHash, h.StoredHashMatches, h.StoredContentHash);

        var latestAuthored = snapshot.Signatures
            .Where(s => s.Meaning == "Authored")
            .Select(s => (long?)s.SignatureId)
            .Max();
        var signatures = snapshot.Signatures.OrderBy(s => s.SignatureId).Select(s => new EvidenceSignature(
            s.SignatureId,
            s.UserId,
            s.UserDisplayName,
            s.Meaning,
            UpperHash(s.ContentHash),
            Utc(s.SignedUtc),
            s.IsSynthetic,
            string.Equals(s.ContentHash, targetHash, StringComparison.OrdinalIgnoreCase),
            latestAuthored is not null && (s.Meaning == "Authored" ? s.SignatureId == latestAuthored : s.SignatureId > latestAuthored))).ToArray();

        return new EvidenceDocument(
            EvidenceFormat.Name,
            EvidenceFormat.Version,
            EvidenceFormat.Notice,
            EvidenceFormat.VerificationScope,
            typeof(EvidenceDocument).Assembly.GetName().Version?.ToString(3) ?? "unknown",
            new EvidenceProduct(h.SetId, h.ProductTitle, h.Labeler),
            new EvidenceChange(h.ChangeRequestId, h.LabelVersionId, h.ChangeTitle, h.Justification, h.Status,
                h.RequiresReview, h.IsSynthetic, h.CreatedBy, h.CreatedByName, Utc(h.CreatedUtc), Utc(h.ClosedUtc)),
            new EvidenceVersion(h.BasedOnVersionId, h.BasedOnSplVersion, h.BasedOnStatus,
                Date(h.BasedOnEffectiveDate), Date(h.BasedOnPublishedDate), UpperHash(h.BasedOnStoredContentHash),
                baselineHash, h.BasedOnStoredHashMatches, baselineSections),
            new EvidenceVersion(h.LabelVersionId, h.SplVersion, h.Status, Date(h.EffectiveDate), Date(h.PublishedDate),
                UpperHash(h.StoredContentHash), targetHash, h.StoredHashMatches, targetSections),
            signatures,
            snapshot.Transitions.OrderBy(t => t.WorkflowTransitionId).Select(t => new EvidenceTransition(
                t.WorkflowTransitionId, t.FromStatus, t.ToStatus, t.UserId, t.UserName, t.Reason, Utc(t.OccurredUtc), t.IsSynthetic)).ToArray(),
            snapshot.AuditEvents.OrderBy(a => a.AuditEventId).Select(a => new EvidenceAuditEvent(
                a.AuditEventId, Utc(a.OccurredUtc), a.UserId, a.UserName, a.Action, a.Detail, a.IsSynthetic)).ToArray());
    }

    public static string Hash(IEnumerable<EvidenceSection> sections) =>
        Convert.ToHexString(ContentHash.Compute(sections.Select(s => new SplSection(
            s.Ordinal, s.ParentOrdinal, s.LoincCode, s.LoincDisplayName, s.SectionKey,
            s.Title, s.ContentText, s.ContentXml, null))));

    static EvidenceSection Section(EvidenceSectionRow s) => new(
        s.LabelSectionId, s.ParentSectionId, s.ParentOrdinal, s.Ordinal, s.LoincCode,
        s.LoincDisplayName, s.SectionKey, s.Title, s.ContentText, s.ContentXml, s.IsHighRisk);

    static void RequireSqlParity(string name, string csharpHash, string sqlHash, bool sqlMatches, string storedHash)
    {
        if (!string.Equals(csharpHash, sqlHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The {name} SQL and C# content hashes differ.");
        if (sqlMatches != string.Equals(csharpHash, storedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The {name} stored-hash result is inconsistent.");
    }

    static string UpperHash(string hash) => hash.ToUpperInvariant();
    static string? Date(DateTime? value) => value?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    static string Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
}
