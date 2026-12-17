using SplRedline.Core.Data;
using SplRedline.Core.Diff;
using SplRedline.Core.Spl;

namespace SplRedline.Tests;

public class LabelDiffTests
{
    static readonly HashSet<string> HighRiskCodes = ["34068-7", "34066-1", "43685-7", "34070-3"];

    internal static IReadOnlyList<StoredSection> Sections(int version)
    {
        var parsed = SplParser.Parse(SplParserTests.Fixture(version)).Sections;
        var risky = new HashSet<int>();
        foreach (var s in parsed)
            if (HighRiskCodes.Contains(s.LoincCode) || (s.ParentOrdinal is { } p && risky.Contains(p)))
                risky.Add(s.Ordinal);
        return parsed.Select(s => new StoredSection(s.Ordinal, s.ParentOrdinal, s.Ordinal, s.LoincCode, s.LoincDisplayName,
            s.SectionKey, s.Title, s.ContentText, s.ContentXml, risky.Contains(s.Ordinal))).ToList();
    }

    static StoredSection Section(int id, string key, string title, string text, bool highRisk = false, int? parent = null) =>
        new(id, parent, id, "42229-5", "UNCLASSIFIED", key, title, text, "", highRisk);

    [Fact]
    public void Same_version_has_no_text_change()
    {
        var d = LabelDiff.Compare(Sections(36), Sections(36));

        Assert.True(d.NoTextChange);
        Assert.False(d.RequiresReview);
        Assert.All(d.Sections, s => Assert.Equal(MatchedBy.Key, s.MatchedBy));
    }

    [Fact]
    public void Dose_change_is_flagged_and_decimal_stays_whole()
    {
        var d = LabelDiff.Compare(
            [Section(1, "34068-7/hypertension", "2.1 Hypertension", "Initial dose is 2.5 mg once daily.")],
            [Section(1, "34068-7/hypertension", "2.1 Hypertension", "Initial dose is 5 mg once daily.")]);

        var s = Assert.Single(d.Sections);
        Assert.Equal(ChangeKind.Modified, s.Kind);
        Assert.Contains(new DiffToken(TokenKind.Deleted, "2.5"), s.Tokens);
        Assert.Contains(new DiffToken(TokenKind.Inserted, "5"), s.Tokens);
        Assert.Equal(["2.5mg"], s.Doses!.Removed);
        Assert.Equal(["5mg"], s.Doses.Added);
        Assert.True(d.RequiresReview);
        Assert.Contains("removed 2.5mg; added 5mg", d.ReviewReasons.Single());
    }

    [Fact]
    public void Low_risk_wording_change_does_not_require_review()
    {
        var d = LabelDiff.Compare(
            [Section(1, "34089-3", "11 DESCRIPTION", "Lisinopril is a white powder.")],
            [Section(1, "34089-3", "11 DESCRIPTION", "Lisinopril is a white to off-white powder.")]);

        Assert.Equal(ChangeKind.Modified, d.Sections.Single().Kind);
        Assert.False(d.RequiresReview);
    }

    [Fact]
    public void Falls_back_to_title_when_key_differs_and_breaks_ties_by_parent()
    {
        StoredSection[] old =
        [
            Section(1, "34067-9", "1 INDICATIONS", ""),
            Section(2, "34067-9/hypertension", "1.1 Hypertension", "a", parent: 1),
            Section(3, "34068-7", "2 DOSAGE", ""),
            Section(4, "34068-7/hypertension", "2.1 Hypertension", "b", parent: 3),
        ];
        // both parents recoded, children keep the title
        StoredSection[] @new =
        [
            Section(11, "x-ind", "1 INDICATIONS", ""),
            Section(12, "x-ind/hypertension", "Hypertension:", "a", parent: 11),
            Section(13, "x-dose", "2 DOSAGE", ""),
            Section(14, "x-dose/hypertension", "Hypertension:", "b", parent: 13),
        ];

        var d = LabelDiff.Compare(old, @new);

        Assert.All(d.Sections, s => Assert.Equal(MatchedBy.Title, s.MatchedBy));
        Assert.Equal(4, d.Sections.Select(s => (s.Old!.LabelSectionId, s.New!.LabelSectionId)).Distinct().Count());
        Assert.Contains(d.Sections, s => s.Old!.LabelSectionId == 4 && s.New!.LabelSectionId == 14);
    }

    [Fact]
    public void Untitled_section_is_named_by_its_loinc_name_in_review_reasons()
    {
        var d = LabelDiff.Compare(
            [Section(1, "root/untitled", "", "Each tablet contains 10 mg.", highRisk: true)],
            [Section(1, "root/untitled", "", "Each tablet contains 20 mg.", highRisk: true)]);

        Assert.Equal("UNCLASSIFIED", d.Sections.Single().Title);
        Assert.All(d.ReviewReasons, r => Assert.Contains("UNCLASSIFIED", r));
        Assert.DoesNotContain(d.ReviewReasons, r => r.Contains(" in :"));
    }

    [Fact]
    public void Removed_sections_keep_their_old_position()
    {
        var d = LabelDiff.Compare(
            [Section(1, "a", "A", "x"), Section(2, "b", "B", "y"), Section(3, "c", "C", "z")],
            [Section(1, "a", "A", "x"), Section(3, "c", "C", "z"), Section(4, "d", "D", "w")]);

        Assert.Equal(["A", "B", "C", "D"], d.Sections.Select(s => s.Title));
        Assert.Equal([ChangeKind.Unchanged, ChangeKind.Removed, ChangeKind.Unchanged, ChangeKind.Added], d.Sections.Select(s => s.Kind));
    }

    [Theory]
    [InlineData("10 mg daily, max 40 mg/day; 0.15 mg/kg; 20 mEq", "10mg 40mg/day 0.15mg/kg 20meq")]
    [InlineData("section 2.5 of the label", "")]
    [InlineData("Incidence 5.7% vs 1.2% placebo", "")]
    public void Dose_values(string text, string expected) =>
        Assert.Equal(expected, string.Join(' ', LabelDiff.DoseValues(text)));

    [Fact]
    public void Html_renderer_encodes_text_and_drops_unknown_markup()
    {
        const string ns = "xmlns=\"urn:hl7-org:v3\"";
        var html = SplHtml.Render(
            $"<paragraph {ns}>Take &lt;script&gt; <content styleCode=\"bold\">10 mg</content>" +
            $"<linkHtml href=\"javascript:alert(1)\">here</linkHtml></paragraph>" +
            $"<table {ns}><tbody><tr><td colspan=\"2\" onclick=\"x\">a</td></tr></tbody></table>");

        Assert.Equal("<p>Take &lt;script&gt; <strong>10 mg</strong>here</p>" +
            "<div class=\"table-scroll\" role=\"region\" tabindex=\"0\" aria-label=\"Table\"><table><tbody><tr><td colspan=\"2\">a</td></tr></tbody></table></div>", html);
    }

    [Fact]
    public void Html_renderer_names_the_table_scroll_region_after_its_encoded_caption()
    {
        var html = SplHtml.Render("<table xmlns=\"urn:hl7-org:v3\"><caption>Table 1: \"Dose\" &lt;mg&gt;</caption><tbody><tr><td>a</td></tr></tbody></table>");
        Assert.StartsWith("<div class=\"table-scroll\" role=\"region\" tabindex=\"0\" aria-label=\"Table 1: &quot;Dose&quot; &lt;mg&gt;\"><table><caption>", html);
    }

    [Fact]
    public void Real_versions_diff_summary()
    {
        foreach (var (a, b) in new[] { (35, 36), (20, 35), (3, 20) })
        {
            var d = LabelDiff.Compare(Sections(a), Sections(b));
            Console.WriteLine($"v{a}->v{b}: unchanged {d.Count(ChangeKind.Unchanged)}, modified {d.Count(ChangeKind.Modified)}, " +
                $"added {d.Count(ChangeKind.Added)}, removed {d.Count(ChangeKind.Removed)}, by title {d.Sections.Count(s => s.MatchedBy == MatchedBy.Title)}");
            foreach (var s in d.Sections.Where(s => s.Kind == ChangeKind.Modified).Take(4))
                Console.WriteLine($"  ~ {s.Title}: {string.Join(" ", s.Tokens.Where(t => t.Kind != TokenKind.Equal).Take(4).Select(t => (t.Kind == TokenKind.Deleted ? "-" : "+") + "[" + t.Text.Trim()[..Math.Min(60, t.Text.Trim().Length)] + "]"))}");
            foreach (var r in d.ReviewReasons.Take(3)) Console.WriteLine($"  ! {r}");
        }
    }
}
