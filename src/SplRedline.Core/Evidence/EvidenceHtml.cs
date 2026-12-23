using System.Text;
using System.Text.Encodings.Web;
using SplRedline.Core.Data;
using SplRedline.Core.Diff;

namespace SplRedline.Core.Evidence;

public static class EvidenceHtml
{
    public static byte[] Render(EvidenceDocument document)
    {
        var b = new StringBuilder();
        void Line(string value = "") => b.Append(value).Append('\n');
        static string H(string? value) => HtmlEncoder.Default.Encode(value ?? "");
        static string Synthetic(bool value) => value ? " <strong class=\"synthetic\">synthetic</strong>" : "";

        var diff = LabelDiff.Compare(Sections(document.Baseline.Sections), Sections(document.Target.Sections));
        var changes = diff.Sections.Where(s => s.Kind != ChangeKind.Unchanged).ToArray();

        Line("<!doctype html>");
        Line("<html lang=\"en\">");
        Line("<head>");
        Line("<meta charset=\"utf-8\">");
        Line("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        Line($"<title>{H(document.Product.Title)} change {document.Change.ChangeRequestId} evidence</title>");
        Line("<style>");
        Line("html{font:15px/1.45 system-ui,sans-serif;color:#111;background:#fff}body{max-width:1100px;margin:2rem auto;padding:0 1.5rem}h1,h2,h3{line-height:1.15}h2{border-bottom:2px solid #111;padding-bottom:.25rem;margin-top:2rem}table{width:100%;border-collapse:collapse;margin:1rem 0;break-inside:avoid}th,td{border:1px solid #777;padding:.4rem;text-align:left;vertical-align:top}code{overflow-wrap:anywhere}.notice{border:3px solid #111;padding:1rem;font-weight:700}.scope{border:1px solid #555;padding:1rem}.facts{display:grid;grid-template-columns:max-content 1fr;gap:.25rem 1rem}.facts dt{font-weight:700}.facts dd{margin:0}.change{border-left:4px solid #555;padding-left:1rem;margin:1.5rem 0}.badge,.synthetic{border:1px solid #111;padding:.05rem .3rem;font-size:.8rem;text-transform:uppercase}del{background:#ddd;text-decoration:line-through}ins{background:#eee;text-decoration:underline}.bad{font-weight:700}.hash{font-family:ui-monospace,monospace}.meta{color:#444}.page-break{break-before:page}@media print{body{max-width:none;margin:0;padding:0}.notice,.scope,.change,table{break-inside:avoid}a{color:inherit;text-decoration:none}@page{margin:15mm}}");
        Line("</style>");
        Line("</head>");
        Line("<body>");
        Line("<header>");
        Line("<p class=\"notice\">" + H(document.Notice) + "</p>");
        Line($"<h1>{H(document.Product.Title)} change-control evidence</h1>");
        Line($"<p>Change {document.Change.ChangeRequestId} · label version {document.Change.LabelVersionId} · {H(document.Change.Status)}{Synthetic(document.Change.IsSynthetic)}</p>");
        Line("<dl class=\"facts\">");
        Fact(Line, "Set ID", document.Product.SetId.ToString());
        Fact(Line, "Change", document.Change.Title);
        Fact(Line, "Justification", document.Change.Justification);
        Fact(Line, "Author", $"{document.Change.CreatedByName} ({document.Change.CreatedBy})");
        Fact(Line, "Created", document.Change.CreatedUtc);
        Fact(Line, "Closed", document.Change.ClosedUtc);
        Fact(Line, "Baseline", VersionName(document.Baseline));
        Fact(Line, "Target", VersionName(document.Target));
        Fact(Line, "Target SHA-256", document.Target.CalculatedContentHash, "hash");
        Line("</dl>");
        Line("<p class=\"scope\"><strong>Verification scope:</strong> " + H(document.VerificationScope) + "</p>");
        Line("</header>");

        Line("<main>");
        Line("<h2>Change summary</h2>");
        Line($"<p>{diff.Count(ChangeKind.Modified)} modified · {diff.Count(ChangeKind.Added)} added · {diff.Count(ChangeKind.Removed)} removed · {diff.Count(ChangeKind.Unchanged)} unchanged.</p>");
        Line($"<p>Reviewer signature: {(document.Change.RequiresReview ? "required" : "not required")}.</p>");
        if (diff.ReviewReasons.Count > 0)
        {
            Line("<ul>");
            foreach (var reason in diff.ReviewReasons) Line($"<li>{H(reason)}</li>");
            Line("</ul>");
        }
        foreach (var change in changes)
        {
            Line("<section class=\"change\">");
            Line($"<h3>{H(change.Title)} <span class=\"badge\">{H(change.Kind.ToString())}</span>{(change.IsHighRisk ? " <span class=\"badge\">high risk</span>" : "")}</h3>");
            if (change.Doses is not null) Line($"<p><strong>Dose or unit change:</strong> {H(change.Doses.Describe())}</p>");
            Line("<p>");
            foreach (var token in change.Tokens)
            {
                var text = H(token.Text);
                b.Append(token.Kind switch
                {
                    TokenKind.Deleted => $"<del>{text}</del>",
                    TokenKind.Inserted => $"<ins>{text}</ins>",
                    _ => text,
                });
            }
            Line("</p>");
            Line("</section>");
        }

        Line("<h2 class=\"page-break\">Signatures</h2>");
        Line("<table><thead><tr><th>ID</th><th>Meaning</th><th>Signer</th><th>Time (UTC)</th><th>Content</th><th>Review round</th></tr></thead><tbody>");
        foreach (var signature in document.Signatures)
        {
            var contentClass = signature.MatchesTargetContent ? "" : "bad";
            var contentResult = signature.MatchesTargetContent ? "matches target" : "historical content";
            var reviewRound = signature.IsCurrentReviewRound ? "current" : "historical";
            Line("<tr><td>" + signature.SignatureId + "</td><td>" + H(signature.Meaning) + "</td><td>"
                + H(signature.UserDisplayName) + " (" + H(signature.UserId) + ")" + Synthetic(signature.IsSynthetic)
                + "</td><td>" + H(signature.SignedUtc) + "</td><td class=\"" + contentClass + "\">" + contentResult
                + "<br><code class=\"hash\">" + H(signature.ContentHash) + "</code></td><td>" + reviewRound + "</td></tr>");
        }
        Line("</tbody></table>");

        Line("<h2>Workflow transitions</h2>");
        Line("<table><thead><tr><th>ID</th><th>Time (UTC)</th><th>Transition</th><th>Actor</th><th>Reason</th></tr></thead><tbody>");
        foreach (var transition in document.Transitions)
            Line("<tr><td>" + transition.WorkflowTransitionId + "</td><td>" + H(transition.OccurredUtc)
                + "</td><td>" + H(transition.FromStatus ?? "start") + " → " + H(transition.ToStatus)
                + "</td><td>" + H(transition.UserName) + " (" + H(transition.UserId) + ")"
                + Synthetic(transition.IsSynthetic) + "</td><td>" + H(transition.Reason) + "</td></tr>");
        Line("</tbody></table>");

        Line("<h2>Version-scoped audit events</h2>");
        Line("<table><thead><tr><th>ID</th><th>Time (UTC)</th><th>Action</th><th>Actor</th><th>Detail</th></tr></thead><tbody>");
        foreach (var audit in document.AuditEvents)
            Line("<tr><td>" + audit.AuditEventId + "</td><td>" + H(audit.OccurredUtc) + "</td><td>"
                + H(audit.Action) + "</td><td>" + H(audit.UserName) + " (" + H(audit.UserId) + ")"
                + Synthetic(audit.IsSynthetic) + "</td><td>" + H(audit.Detail) + "</td></tr>");
        Line("</tbody></table>");

        Line("<h2>Content hashes</h2>");
        HashRow(Line, "Baseline", document.Baseline);
        HashRow(Line, "Target", document.Target);
        Line("</main>");
        Line($"<footer><p class=\"meta\">SPL Redline evidence format v{document.FormatVersion}; exporter {H(document.ExporterVersion)}. The complete machine-readable snapshot is in evidence.json.</p></footer>");
        Line("</body>");
        Line("</html>");
        return Encoding.UTF8.GetBytes(b.ToString());
    }

    static IReadOnlyList<StoredSection> Sections(IEnumerable<EvidenceSection> sections) => sections
        .Select(s => new StoredSection(s.LabelSectionId, s.ParentSectionId, s.Ordinal, s.LoincCode,
            s.LoincDisplayName, s.SectionKey, s.Title, s.ContentText, s.ContentXml, s.IsHighRisk))
        .ToArray();

    static string VersionName(EvidenceVersion version) =>
        version.SplVersion is int spl ? $"SPL v{spl}, database version {version.LabelVersionId}" : $"database version {version.LabelVersionId}";

    static void Fact(Action<string> line, string term, string value, string? css = null)
    {
        var attribute = css is null ? "" : " class=\"" + css + "\"";
        line("<dt>" + HtmlEncoder.Default.Encode(term) + "</dt><dd" + attribute + ">"
            + HtmlEncoder.Default.Encode(value) + "</dd>");
    }

    static void HashRow(Action<string> line, string label, EvidenceVersion version)
    {
        line($"<h3>{label}</h3>");
        var resultClass = version.StoredHashMatches ? "" : "bad";
        var result = version.StoredHashMatches ? "match" : "mismatch";
        line("<p>Stored: <code class=\"hash\">" + version.StoredContentHash
            + "</code><br>Calculated: <code class=\"hash\">" + version.CalculatedContentHash
            + "</code><br>Result: <strong class=\"" + resultClass + "\">" + result + "</strong></p>");
    }
}
