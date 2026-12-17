using System.Text.RegularExpressions;
using DiffPlex;
using DiffPlex.Chunkers;
using SplRedline.Core.Data;
using SplRedline.Core.Spl;

namespace SplRedline.Core.Diff;

public enum ChangeKind { Unchanged, Modified, Added, Removed }

public enum MatchedBy { None, Key, Title }

public enum TokenKind { Equal, Deleted, Inserted }

public sealed record DiffToken(TokenKind Kind, string Text);

public sealed record DoseChange(IReadOnlyList<string> Removed, IReadOnlyList<string> Added)
{
    public string Describe() => string.Join("; ", new[]
    {
        Removed.Count > 0 ? $"removed {string.Join(", ", Removed)}" : null,
        Added.Count > 0 ? $"added {string.Join(", ", Added)}" : null,
    }.OfType<string>());
}

public sealed record SectionDiff(
    ChangeKind Kind,
    MatchedBy MatchedBy,
    StoredSection? Old,
    StoredSection? New,
    IReadOnlyList<DiffToken> Tokens,
    DoseChange? Doses)
{
    public string Title => (New ?? Old!).DisplayTitle;
    public bool TitleChanged => Old is not null && New is not null && Old.Title != New.Title;
    public bool IsHighRisk => (Old?.IsHighRisk ?? false) || (New?.IsHighRisk ?? false);
}

public sealed record LabelDiffResult(IReadOnlyList<SectionDiff> Sections, IReadOnlyList<string> ReviewReasons)
{
    // republished versions often differ only in listing data or markup
    public bool NoTextChange => Sections.All(s => s.Kind == ChangeKind.Unchanged);
    public bool RequiresReview => ReviewReasons.Count > 0;
    public int Count(ChangeKind kind) => Sections.Count(s => s.Kind == kind);
}

public static partial class LabelDiff
{
    public static LabelDiffResult Compare(IReadOnlyList<StoredSection> oldSections, IReadOnlyList<StoredSection> newSections)
    {
        var pairs = Match(oldSections, newSections);
        var diffs = Order(pairs, oldSections, newSections).Select(Diff).ToList();

        var reasons = new List<string>();
        foreach (var d in diffs.Where(d => d.Kind != ChangeKind.Unchanged))
        {
            if (d.IsHighRisk)
                reasons.Add($"High-risk section {d.Kind.ToString().ToLowerInvariant()}: {d.Title.TrimEnd(':')}");
            if (d.Doses is { } doses)
                reasons.Add($"Dose or unit values changed in {d.Title.TrimEnd(':')}: {doses.Describe()}");
        }
        return new LabelDiffResult(diffs, reasons);
    }

    // old section id -> new section, by section key first, then by normalized title
    static Dictionary<int, (StoredSection New, MatchedBy By)> Match(IReadOnlyList<StoredSection> oldSections, IReadOnlyList<StoredSection> newSections)
    {
        var matches = new Dictionary<int, (StoredSection, MatchedBy)>();
        var newToOld = new Dictionary<int, int>();
        var oldByKey = oldSections.ToDictionary(s => s.SectionKey);

        foreach (var n in newSections)
            if (oldByKey.TryGetValue(n.SectionKey, out var o))
            {
                matches[o.LabelSectionId] = (n, MatchedBy.Key);
                newToOld[n.LabelSectionId] = o.LabelSectionId;
            }

        var remaining = oldSections.Where(o => !matches.ContainsKey(o.LabelSectionId))
            .ToLookup(o => SectionKeys.NormalizeTitle(o.Title));
        // document order puts parents first, so a child can use its parent's match to break title ties
        foreach (var n in newSections.Where(n => !newToOld.ContainsKey(n.LabelSectionId)))
        {
            var title = SectionKeys.NormalizeTitle(n.Title);
            if (title.Length == 0) continue;
            var candidates = remaining[title].Where(o => !matches.ContainsKey(o.LabelSectionId)).ToList();
            var parentMatch = n.ParentSectionId is { } p && newToOld.TryGetValue(p, out var op) ? op : (int?)null;
            var pick = candidates.Count == 1 ? candidates[0]
                : candidates.Where(o => o.ParentSectionId == parentMatch).Take(2).ToList() is [var only] ? only
                : null;
            if (pick is null) continue;
            matches[pick.LabelSectionId] = (n, MatchedBy.Title);
            newToOld[n.LabelSectionId] = pick.LabelSectionId;
        }
        return matches;
    }

    // new document order, removed sections placed where they sat in the old document
    static IEnumerable<(StoredSection? Old, StoredSection? New, MatchedBy By)> Order(
        Dictionary<int, (StoredSection New, MatchedBy By)> matches, IReadOnlyList<StoredSection> oldSections, IReadOnlyList<StoredSection> newSections)
    {
        var oldByNewId = matches.ToDictionary(m => m.Value.New.LabelSectionId, m => oldSections.First(o => o.LabelSectionId == m.Key));
        var removed = new Queue<StoredSection>(oldSections.Where(o => !matches.ContainsKey(o.LabelSectionId)).OrderBy(o => o.Ordinal));

        foreach (var n in newSections.OrderBy(s => s.Ordinal))
        {
            var o = oldByNewId.GetValueOrDefault(n.LabelSectionId);
            while (o is not null && removed.Count > 0 && removed.Peek().Ordinal < o.Ordinal)
                yield return (removed.Dequeue(), null, MatchedBy.None);
            yield return (o, n, o is null ? MatchedBy.None : matches[o.LabelSectionId].By);
        }
        while (removed.Count > 0)
            yield return (removed.Dequeue(), null, MatchedBy.None);
    }

    static SectionDiff Diff((StoredSection? Old, StoredSection? New, MatchedBy By) p)
    {
        var (o, n, by) = p;
        if (o is null)
            return new SectionDiff(ChangeKind.Added, by, null, n, [new DiffToken(TokenKind.Inserted, n!.ContentText)], Doses("", n.ContentText));
        if (n is null)
            return new SectionDiff(ChangeKind.Removed, by, o, null, [new DiffToken(TokenKind.Deleted, o.ContentText)], Doses(o.ContentText, ""));
        if (o.Title == n.Title && o.ContentText == n.ContentText)
            return new SectionDiff(ChangeKind.Unchanged, by, o, n, [], null);
        return new SectionDiff(ChangeKind.Modified, by, o, n, WordDiff(o.ContentText, n.ContentText), Doses(o.ContentText, n.ContentText));
    }

    public static IReadOnlyList<DiffToken> WordDiff(string oldText, string newText)
    {
        var r = Differ.Instance.CreateDiffs(oldText, newText, false, false, Chunker);
        var tokens = new List<DiffToken>();
        var a = 0;
        foreach (var block in r.DiffBlocks)
        {
            Add(tokens, TokenKind.Equal, r.PiecesOld, a, block.DeleteStartA - a);
            Add(tokens, TokenKind.Deleted, r.PiecesOld, block.DeleteStartA, block.DeleteCountA);
            Add(tokens, TokenKind.Inserted, r.PiecesNew, block.InsertStartB, block.InsertCountB);
            a = block.DeleteStartA + block.DeleteCountA;
        }
        Add(tokens, TokenKind.Equal, r.PiecesOld, a, r.PiecesOld.Count - a);
        return tokens;
    }

    // merges runs of the same kind so the view gets one <ins> per change
    static void Add(List<DiffToken> tokens, TokenKind kind, IReadOnlyList<string> pieces, int start, int count)
    {
        if (count <= 0) return;
        var text = string.Concat(pieces.Skip(start).Take(count));
        if (tokens.Count > 0 && tokens[^1].Kind == kind)
            tokens[^1] = tokens[^1] with { Text = tokens[^1].Text + text };
        else
            tokens.Add(new DiffToken(kind, text));
    }

    // no %: incidence tables would flood every adverse reactions diff, and strength changes
    // still trigger review through the high-risk dosage forms and strengths section
    // decimal numbers stay whole so "2.5 mg" -> "5 mg" shows 2.5 replaced, not "2." deleted
    static readonly IChunker Chunker = new CustomFunctionChunker(s => Token().Matches(s).Select(m => m.Value).ToArray());

    static DoseChange? Doses(string oldText, string newText)
    {
        var before = DoseValues(oldText);
        var after = DoseValues(newText);
        var removed = Subtract(before, after);
        var added = Subtract(after, before);
        return removed.Count == 0 && added.Count == 0 ? null : new DoseChange(removed, added);
    }

    public static List<string> DoseValues(string text) =>
        Dose().Matches(text).Select(m => Whitespace().Replace(m.Value, "").ToLowerInvariant()).ToList();

    // multiset difference, "10mg" twice before and once after counts as one removal
    static List<string> Subtract(List<string> a, List<string> b)
    {
        var rest = b.ToList();
        return a.Where(x => !rest.Remove(x)).ToList();
    }

    [GeneratedRegex(@"\d+(?:[.,]\d+)*|\w+|\s+|[^\w\s]")]
    private static partial Regex Token();

    [GeneratedRegex(@"(?<![\w.])\d+(?:[.,]\d+)?\s*(?:mg|mcg|µg|g|kg|mL|L|units?|IU|mEq|mmol)(?:\s*/\s*(?:kg|m2|m²|day|dose|mL|L|h|hr|hour|min))?(?!\w)", RegexOptions.IgnoreCase)]
    private static partial Regex Dose();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
