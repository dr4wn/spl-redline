using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace SplRedline.Core.Spl;

public sealed record SplSection(
    int Ordinal,
    int? ParentOrdinal,
    string LoincCode,
    string LoincDisplayName,
    string SectionKey,
    string Title,
    string ContentText,
    string ContentXml,
    Guid? SplSectionId);

public sealed record SplNdc(string Ndc, string ProprietaryName);

public sealed record SplDocument(
    Guid DocumentId,
    Guid SetId,
    int Version,
    DateOnly? EffectiveDate,
    string? Labeler,
    IReadOnlyList<SplSection> Sections,
    IReadOnlyList<SplNdc> Ndcs);

public static partial class SplParser
{
    static readonly XNamespace V = "urn:hl7-org:v3";
    const string LoincSystem = "2.16.840.1.113883.6.1";
    const string NdcSystem = "2.16.840.1.113883.6.69";
    public const string UnclassifiedCode = "42229-5";
    // product listing data, no reviewable text
    const string ListingDataCode = "48780-1";

    static readonly HashSet<string> BlockElements =
        ["paragraph", "item", "tr", "caption", "br", "list", "table", "thead", "tbody", "tfoot"];

    // elements an edited section body may contain; anything else is likely a typo
    static readonly HashSet<string> TextElements =
        ["br", "caption", "col", "colgroup", "content", "footnote", "footnoteRef", "item", "linkHtml", "list",
         "paragraph", "renderMultiMedia", "sub", "sup", "table", "tbody", "td", "tfoot", "th", "thead", "tr"];

    public const int MaxFragmentLength = 1_000_000;

    // validates an edited section body and derives xml and text exactly as import does, so unchanged input keeps its hash
    public static (string ContentXml, string ContentText) ParseFragment(string xml)
    {
        if (xml.Length > MaxFragmentLength)
            throw new FormatException($"Section text is over {MaxFragmentLength:N0} characters.");
        XElement root;
        try
        {
            root = XElement.Parse($"<text xmlns=\"{V.NamespaceName}\">{xml}</text>", LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex)
        {
            throw new FormatException($"Not well-formed SPL XML: {ex.Message}", ex);
        }
        if (root.Descendants().FirstOrDefault(e => e.Name.Namespace != V || !TextElements.Contains(e.Name.LocalName)) is { } bad)
            throw new FormatException($"<{bad.Name.LocalName}> is not allowed in section text.");
        return (string.Concat(root.Nodes().Select(n => n.ToString(SaveOptions.DisableFormatting))), BlockText(root));
    }

    public static SplDocument Parse(string xml)
    {
        var root = XDocument.Parse(xml, LoadOptions.PreserveWhitespace).Root
            ?? throw new FormatException("Empty SPL document.");
        if (root.Name != V + "document")
            throw new FormatException($"Expected HL7 v3 <document>, got <{root.Name.LocalName}>.");

        var sections = new List<SplSection>();
        var usedKeys = new Dictionary<string, int>(StringComparer.Ordinal);
        var topLevel = root.Elements(V + "component").Elements(V + "structuredBody")
            .Elements(V + "component").Elements(V + "section");
        foreach (var s in topLevel)
            Walk(s, null, null, sections, usedKeys);

        return new SplDocument(
            DocumentId: RequiredGuid(root.Element(V + "id")?.Attribute("root")?.Value, "document id"),
            SetId: RequiredGuid(root.Element(V + "setId")?.Attribute("root")?.Value, "setId"),
            Version: int.Parse(root.Element(V + "versionNumber")?.Attribute("value")?.Value
                ?? throw new FormatException("Missing versionNumber."), CultureInfo.InvariantCulture),
            EffectiveDate: ParseHl7Date(root.Element(V + "effectiveTime")?.Attribute("value")?.Value),
            Labeler: Clean(root.Element(V + "author")?.Element(V + "assignedEntity")
                ?.Element(V + "representedOrganization")?.Element(V + "name")?.Value),
            Sections: sections,
            Ndcs: ParseNdcs(root));
    }

    static void Walk(XElement section, int? parentOrdinal, string? parentKey,
        List<SplSection> output, Dictionary<string, int> usedKeys)
    {
        var codeEl = section.Element(V + "code");
        var code = codeEl?.Attribute("codeSystem")?.Value == LoincSystem ? codeEl.Attribute("code")?.Value : null;
        if (code == ListingDataCode)
            return;

        code ??= UnclassifiedCode;
        var title = Clean(Text(section.Element(V + "title"))) ?? "";
        var key = UniqueKey(SectionKeys.Build(code, title, parentKey), usedKeys);
        var textEl = section.Element(V + "text");
        var ordinal = output.Count + 1;

        output.Add(new SplSection(
            Ordinal: ordinal,
            ParentOrdinal: parentOrdinal,
            LoincCode: code,
            LoincDisplayName: codeEl?.Attribute("displayName")?.Value ?? code,
            SectionKey: key,
            Title: title,
            ContentText: textEl is null ? "" : BlockText(textEl),
            ContentXml: textEl is null ? "" : string.Concat(textEl.Nodes().Select(n => n.ToString(SaveOptions.DisableFormatting))),
            SplSectionId: Guid.TryParse(section.Element(V + "id")?.Attribute("root")?.Value, out var id) ? id : null));

        foreach (var child in section.Elements(V + "component").Elements(V + "section"))
            Walk(child, ordinal, key, output, usedKeys);
    }

    // repeated keys (six principal display panels) get #2, #3 in document order
    static string UniqueKey(string key, Dictionary<string, int> used)
    {
        var n = used.GetValueOrDefault(key) + 1;
        used[key] = n;
        return n == 1 ? key : $"{key}#{n}";
    }

    static IReadOnlyList<SplNdc> ParseNdcs(XElement root) =>
        root.Descendants(V + "manufacturedProduct")
            .Select(mp => (code: mp.Element(V + "code"), name: mp.Element(V + "name")))
            .Where(x => x.code?.Attribute("codeSystem")?.Value == NdcSystem && x.name is not null)
            .Select(x => new SplNdc(x.code!.Attribute("code")!.Value, Clean(x.name!.Value) ?? ""))
            .DistinctBy(n => n.Ndc)
            .ToList();

    static string Text(XElement? e) => e is null ? "" : string.Concat(e.DescendantNodes().OfType<XText>().Select(t => t.Value));

    static string BlockText(XElement e)
    {
        var sb = new StringBuilder();
        Append(e, sb);
        return string.Join('\n', sb.ToString().Split('\n').Select(l => Clean(l)).Where(l => l is not null));
    }

    static void Append(XElement e, StringBuilder sb)
    {
        foreach (var node in e.Nodes())
        {
            // source line breaks are formatting; only block elements end a line
            if (node is XText t) sb.Append(Whitespace().Replace(t.Value, " "));
            else if (node is XElement child)
            {
                if (child.Name.LocalName == "td" || child.Name.LocalName == "th") sb.Append(" | ");
                Append(child, sb);
                if (BlockElements.Contains(child.Name.LocalName)) sb.Append('\n');
            }
        }
    }

    static string? Clean(string? s)
    {
        if (s is null) return null;
        var c = Whitespace().Replace(s, " ").Trim();
        return c.Length == 0 ? null : c;
    }

    static Guid RequiredGuid(string? value, string what) =>
        Guid.TryParse(value, out var g) ? g : throw new FormatException($"Missing or invalid {what}.");

    static DateOnly? ParseHl7Date(string? value) =>
        value is { Length: >= 8 } && DateOnly.TryParseExact(value[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : null;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
