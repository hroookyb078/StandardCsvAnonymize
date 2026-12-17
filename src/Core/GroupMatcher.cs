using System.Buffers;

namespace StandardCsvAnonymize.Core;

// Priority is independent of file order and of sorting or filtering in the UI.
public enum HeaderMatch { Exact, Prefix, Suffix, Contains }

internal sealed class GroupMatcher
{
    private readonly Dictionary<string, GroupEntry> _exact;
    private readonly Bucket[] _patterns;

    public GroupMatcher(IEnumerable<GroupEntry> entries)
    {
        var groups = entries.ToLookup(e => e.Match);
        _exact = groups[HeaderMatch.Exact].ToDictionary(e => e.Header, StringComparer.Ordinal);
        _patterns = new[] { HeaderMatch.Prefix, HeaderMatch.Suffix, HeaderMatch.Contains }
            .SelectMany(mode => groups[mode].GroupBy(e => e.Header.Length)
                .OrderByDescending(g => g.Key).Select(g => new Bucket(mode, g.Key, g)))
            .ToArray();
    }

    public GroupEntry? Find(string header)
    {
        if (_exact.TryGetValue(header, out var exact)) return exact;
        foreach (var bucket in _patterns)
            if (bucket.Find(header) is { } match) return match;
        return null;
    }

    // Group by length so the longest rule wins. For equal-length partial matches,
    // IndexOfAny picks the first occurrence in the header, regardless of insertion order.
    private sealed class Bucket(HeaderMatch mode, int length, IEnumerable<GroupEntry> entries)
    {
        private readonly Dictionary<string, GroupEntry> _index = entries.ToDictionary(e => e.Header, StringComparer.Ordinal);
        private readonly SearchValues<string>? _terms = mode == HeaderMatch.Contains
            ? SearchValues.Create(entries.Select(e => e.Header).ToArray(), StringComparison.Ordinal) : null;

        public GroupEntry? Find(ReadOnlySpan<char> header)
        {
            if (length > header.Length) return null;
            int start = mode switch
            {
                HeaderMatch.Prefix => 0,
                HeaderMatch.Suffix => header.Length - length,
                _ => header.IndexOfAny(_terms!)
            };
            if (start < 0) return null;
            var lookup = _index.GetAlternateLookup<ReadOnlySpan<char>>();
            return lookup.TryGetValue(header.Slice(start, length), out var entry) ? entry : null;
        }
    }
}

public sealed record GroupHit(int Column, string Header, GroupEntry Entry, bool Duplicate);

// Review and apply the same set of matches. No rules, keys or sample data are
// copied into the CSV assignments until the user accepts the review.
public sealed class GroupResolution
{
    public string Name { get; }
    public IReadOnlyList<string> Headers { get; }
    public IReadOnlyList<GroupHit> Hits { get; }
    public GroupMatch Summary { get; }

    internal GroupResolution(MaskingGroup group, string[] headers)
    {
        Name = group.Name;
        Headers = Array.AsReadOnly(headers);
        var matcher = new GroupMatcher(group.Entries);
        var duplicates = headers.GroupBy(h => h, StringComparer.Ordinal)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var hits = new List<GroupHit>();
        for (int i = 0; i < headers.Length; i++)
        {
            var header = headers[i];
            if (matcher.Find(header) is { } entry)
                hits.Add(new(i + 1, header, entry, duplicates.Contains(header)));
        }
        Hits = hits.AsReadOnly();
        Summary = new(hits.Count, hits.Count(h => h.Entry.Method == Method.Keep), hits.Count(h => h.Duplicate));
    }

    public Assignment[]? Apply(IReadOnlyList<Assignment> current, ChooseRule choose)
    {
        if (!Headers.SequenceEqual(current.Select(a => a.Header), StringComparer.Ordinal))
            throw new UserError("確認した列と現在の列が異なります。辞書を適用し直してください。");
        var result = current.ToArray();
        var conflicts = new List<(int Index, GroupConflict Item)>();
        foreach (var hit in Hits)
        {
            int i = hit.Column - 1;
            var a = current[i];
            var rule = hit.Entry.ToRule();
            if (rule == a.Rule && a.Origin != Origin.Candidate) continue;
            if (hit.Duplicate || a.Rule != Rule.Unset && a.Rule != rule)
            {
                conflicts.Add((i, new(a.Header, [
                    new($"変更前　CSV {hit.Column} 列目" + (a.Origin == Origin.Candidate ? "（承認待ち）" : ""), a.Rule),
                    new("変更後　辞書の設定", rule, hit.Entry)])));
            }
            result[i] = new(a.Header, rule, Origin.Group);
        }
        if (MaskingGroup.Resolve(conflicts, choose) is not { } answers) return null;
        for (int i = 0; i < conflicts.Count; i++)
            if (answers[i] == 0) result[conflicts[i].Index] = current[conflicts[i].Index];
        return result;
    }
}
