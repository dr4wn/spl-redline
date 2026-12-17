using SplRedline.Core.Spl;

namespace SplRedline.Tests;

public class SplParserTests
{
    internal static readonly Guid LisinoprilSetId = Guid.Parse("43e2c8d1-3704-4323-bcaf-f582572b81f7");

    internal static string Fixture(int version) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "spl", $"lisinopril-actavis-v{version}.xml"));

    [Theory]
    [InlineData("2.1 Hypertension", "hypertension")]
    [InlineData("Hypertension:", "hypertension")]
    [InlineData("  12.3   Pharmacokinetics ", "pharmacokinetics")]
    [InlineData("5.2 Angioedema and Anaphylactoid Reactions", "angioedema and anaphylactoid reactions")]
    [InlineData("Leukopenia/Neutropenia/Agranulocytosis:", "leukopenia/neutropenia/agranulocytosis")]
    public void NormalizeTitle_strips_numbering_and_trailing_colon(string title, string expected) =>
        Assert.Equal(expected, SectionKeys.NormalizeTitle(title));

    [Fact]
    public void Parses_document_header()
    {
        var doc = SplParser.Parse(Fixture(36));

        Assert.Equal(LisinoprilSetId, doc.SetId);
        Assert.Equal(36, doc.Version);
        Assert.Equal("Actavis Pharma, Inc.", doc.Labeler);
        Assert.NotNull(doc.EffectiveDate);
        Assert.Contains(doc.Ndcs, n => n.Ndc == "0591-0405");
    }

    [Fact]
    public void Unclassified_subsections_key_on_coded_parent_and_title()
    {
        var doc = SplParser.Parse(Fixture(36));

        var dosing = doc.Sections.Single(s => s.SectionKey == "34068-7/hypertension");
        Assert.Equal(SplParser.UnclassifiedCode, dosing.LoincCode);
        Assert.Equal("34068-7", doc.Sections.Single(s => s.Ordinal == dosing.ParentOrdinal).SectionKey);
        Assert.Contains("mg", dosing.ContentText);
        // indications 1.1 has the same title, the parent keeps them apart
        Assert.Contains(doc.Sections, s => s.SectionKey == "34067-9/hypertension");
    }

    [Fact]
    public void Keys_are_unique_and_listing_data_is_skipped()
    {
        var doc = SplParser.Parse(Fixture(36));

        Assert.Equal(doc.Sections.Count, doc.Sections.Select(s => s.SectionKey).Distinct().Count());
        Assert.DoesNotContain(doc.Sections, s => s.LoincCode == "48780-1");
        Assert.Contains(doc.Sections, s => s.SectionKey == "51945-4#2");
    }

    [Fact]
    public void Adjacent_versions_share_almost_all_keys()
    {
        var v35 = SplParser.Parse(Fixture(35)).Sections.Select(s => s.SectionKey).ToHashSet();
        var v36 = SplParser.Parse(Fixture(36)).Sections.Select(s => s.SectionKey).ToHashSet();

        Assert.True(v35.SetEquals(v36), $"only in 35: {string.Join(", ", v35.Except(v36))}; only in 36: {string.Join(", ", v36.Except(v35))}");
    }

    [Fact]
    public void Content_hash_is_stable_and_changes_with_content()
    {
        var a = ContentHash.Compute(SplParser.Parse(Fixture(36)).Sections);
        var b = ContentHash.Compute(SplParser.Parse(Fixture(36)).Sections);
        var c = ContentHash.Compute(SplParser.Parse(Fixture(35)).Sections);

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    // line breaks that only format the source xml are spaces, not paragraph breaks
    [Fact]
    public void Inline_cross_references_stay_on_their_line()
    {
        var mi = SplParser.Parse(Fixture(36)).Sections.Single(s => s.Title.StartsWith("1.3 "));
        Assert.Contains("[see Clinical Studies ( 14.3 )]", mi.ContentText);
        Assert.DoesNotContain("(\n", mi.ContentText);

        var (_, text) = SplParser.ParseFragment("<paragraph>see (\n<linkHtml href=\"#a\">14.3</linkHtml>\n)</paragraph><paragraph>next</paragraph>");
        Assert.Equal("see ( 14.3 )\nnext", text);
    }

    [Fact]
    public void Rejects_non_spl_xml() =>
        Assert.Throws<FormatException>(() => SplParser.Parse("<html/>"));

    [Theory]
    [InlineData(3), InlineData(20), InlineData(35), InlineData(36)]
    public void Unchanged_section_xml_round_trips_through_the_edit_parser(int version)
    {
        foreach (var s in SplParser.Parse(Fixture(version)).Sections)
        {
            var (xml, text) = SplParser.ParseFragment(s.ContentXml);
            Assert.Equal(s.ContentXml, xml);
            Assert.Equal(s.ContentText, text);
        }
    }

    [Theory]
    [InlineData("<paragraph>open")]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<paragraph xmlns=\"urn:other\">x</paragraph>")]
    [InlineData("</text><text>")]
    [InlineData("<!DOCTYPE x [<!ENTITY e \"boom\">]><paragraph>&e;</paragraph>")]
    public void Edit_parser_rejects_bad_fragments(string xml) =>
        Assert.Throws<FormatException>(() => SplParser.ParseFragment(xml));
}
