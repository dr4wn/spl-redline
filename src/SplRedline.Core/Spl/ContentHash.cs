using System.Security.Cryptography;
using System.Text;

namespace SplRedline.Core.Spl;

// signatures bind to this hash, so field order and separators must never change
public static class ContentHash
{
    public static byte[] Compute(IEnumerable<SplSection> sections)
    {
        var sb = new StringBuilder();
        foreach (var s in sections.OrderBy(s => s.Ordinal))
            sb.Append(s.SectionKey).Append('\u001f')
              .Append(s.Title).Append('\u001f')
              .Append(s.ContentXml).Append('\u001e');
        return SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
    }
}
