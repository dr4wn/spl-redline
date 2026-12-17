using System.Net;
using System.Text;
using System.Xml.Linq;

namespace SplRedline.Core.Spl;

// whitelist renderer: only the tags below are emitted, every text node is encoded, no attributes pass through except col/row spans
public static class SplHtml
{
    static readonly XNamespace V = "urn:hl7-org:v3";

    static readonly Dictionary<string, string> Direct = new()
    {
        ["paragraph"] = "p", ["item"] = "li", ["table"] = "table", ["thead"] = "thead", ["tbody"] = "tbody",
        ["tfoot"] = "tfoot", ["tr"] = "tr", ["td"] = "td", ["th"] = "th", ["caption"] = "caption",
        ["sup"] = "sup", ["sub"] = "sub",
    };

    public static string Render(string contentXml)
    {
        if (contentXml.Length == 0) return "";
        var root = XElement.Parse($"<text xmlns=\"{V.NamespaceName}\">{contentXml}</text>");
        var sb = new StringBuilder();
        RenderChildren(root, sb);
        return sb.ToString();
    }

    static void RenderChildren(XElement e, StringBuilder sb)
    {
        foreach (var node in e.Nodes())
        {
            if (node is XText t) sb.Append(WebUtility.HtmlEncode(t.Value));
            else if (node is XElement child) RenderElement(child, sb);
        }
    }

    static void RenderElement(XElement e, StringBuilder sb)
    {
        var name = e.Name.LocalName;
        if (name == "br") { sb.Append("<br>"); return; }
        if (name == "renderMultiMedia") { sb.Append("<span class=\"media\">[image]</span>"); return; }

        string? tag = name switch
        {
            "list" => e.Attribute("listType")?.Value == "ordered" ? "ol" : "ul",
            "content" => StyleTag(e.Attribute("styleCode")?.Value),
            _ => Direct.GetValueOrDefault(name),
        };
        if (tag is null) { RenderChildren(e, sb); return; }

        // wide label tables scroll in their own focusable box so the page still reflows at 320px (wcag 1.4.10)
        if (tag == "table")
        {
            var caption = e.Element(V + "caption")?.Value.Trim();
            var label = string.IsNullOrEmpty(caption) ? "Table" : caption.Length > 80 ? caption[..80] : caption;
            sb.Append("<div class=\"table-scroll\" role=\"region\" tabindex=\"0\" aria-label=\"").Append(WebUtility.HtmlEncode(label)).Append("\">");
        }

        sb.Append('<').Append(tag);
        if (tag is "td" or "th")
            foreach (var span in new[] { "colspan", "rowspan" })
                if (int.TryParse(e.Attribute(span)?.Value, out var n) && n is > 1 and < 100)
                    sb.Append(' ').Append(span).Append("=\"").Append(n).Append('"');
        sb.Append('>');
        RenderChildren(e, sb);
        sb.Append("</").Append(tag).Append('>');
        if (tag == "table") sb.Append("</div>");
    }

    static string? StyleTag(string? styleCode) => styleCode?.ToLowerInvariant() switch
    {
        { } s when s.Contains("bold") => "strong",
        { } s when s.Contains("italics") => "em",
        { } s when s.Contains("underline") => "u",
        _ => null,
    };
}
