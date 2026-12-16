namespace StandardCsvAnonymize.Core;

// No file paths, samples, column positions or session keys belong in a shared group.
public sealed record GroupEntry(string Header, Method Method, Parameters Parameters, string? Reason = null)
{
    public Rule ToRule() => new(Method, Parameters, Reason);
    internal static GroupEntry From(string header, Rule rule) => new(header, rule.Method, rule.Parameters, rule.Reason);
}

public sealed record RuleOption(string Source, Rule Rule);
public sealed record GroupConflict(string Header, RuleOption[] Options, bool HasPrevious = true)
{
    public bool HasSingleChange => HasPrevious && Options.Length == 2;
    public int Position { get; init; } = 1;
    public int Total { get; init; } = 1;
}

public readonly record struct RuleChoice(int Index, bool ApplyToAll = false)
{
    public static implicit operator RuleChoice(int index) => new(index);
}

public sealed record GroupMatch(int Columns, int Kept, int Duplicates);
public delegate RuleChoice? ChooseRule(GroupConflict conflict);

public sealed record MaskingGroup(int SchemaVersion, string Name, DateTimeOffset SavedAt, GroupEntry[] Entries)
{
    public static MaskingGroup Create(string name) => new(1, name, DateTimeOffset.UtcNow, []);

    public void Validate()
    {
        if (SchemaVersion != 1 || SavedAt == default || Entries is not { Length: <= 50000 })
            throw new UserError("辞書のバージョン、日時または項目数が不正です。上限は50,000項目です。");
        Layout.ValidateName(Name, "辞書");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < Entries.Length; i++)
        {
            var entry = Entries[i];
            if (entry == null || !Layout.IsValidHeader(entry.Header) || !seen.Add(entry.Header))
                throw new UserError($"辞書の {i + 1} 項目目のヘッダーが不正または重複しています。");
            if (entry.ToRule().Error is { } error)
                throw new UserError($"辞書の {i + 1} 項目目：{error}");
        }
    }

    public GroupMatch Match(IEnumerable<string> headers)
    {
        var map = Entries.ToDictionary(e => e.Header, StringComparer.Ordinal);
        var matched = headers.Where(map.ContainsKey).ToArray();
        int duplicates = matched.GroupBy(h => h, StringComparer.Ordinal).Where(g => g.Count() > 1).Sum(g => g.Count());
        return new(matched.Length, matched.Count(h => map[h].Method == Method.Keep), duplicates);
    }

    // Batch decisions cover this operation only, including earlier individual choices.
    // A new duplicate has no "before", and two different replacements have no single "after".
    private static int[]? Resolve(List<(int Index, GroupConflict Item)> conflicts, ChooseRule choose)
    {
        int? all = null;
        var answers = new int[conflicts.Count];
        for (int i = 0; i < conflicts.Count; i++)
        {
            var item = conflicts[i].Item;
            if (all == 0 && item.HasPrevious || all == 1 && item.HasSingleChange) continue;
            if (choose(item with { Position = i + 1, Total = conflicts.Count }) is not { } answer) return null;
            if (answer.Index < 0 || answer.Index >= item.Options.Length ||
                answer.ApplyToAll && !(answer.Index == 0 && item.HasPrevious || answer.Index == 1 && item.HasSingleChange))
                throw new UserError("使用する設定を選択してください。");
            answers[i] = answer.Index;
            if (answer.ApplyToAll) all = answer.Index;
        }
        for (int i = 0; i < conflicts.Count; i++)
        {
            var item = conflicts[i].Item;
            if (all == 0 && item.HasPrevious) answers[i] = 0;
            if (all == 1 && item.HasSingleChange) answers[i] = 1;
        }
        return answers;
    }

    // Return a new plan only after every conflict has been resolved. Cancellation is all-or-nothing.
    public Assignment[]? Apply(IReadOnlyList<Assignment> current, ChooseRule choose)
    {
        Validate();
        var rules = Entries.ToDictionary(e => e.Header, e => e.ToRule(), StringComparer.Ordinal);
        var duplicates = current.GroupBy(a => a.Header, StringComparer.Ordinal)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var result = current.ToArray();
        var conflicts = new List<(int Index, GroupConflict Item)>();
        for (int i = 0; i < result.Length; i++)
        {
            var a = current[i];
            if (!rules.TryGetValue(a.Header, out var rule) || rule == a.Rule && a.Origin != Origin.Candidate) continue;
            if (duplicates.Contains(a.Header) || a.Rule != Rule.Unset && a.Rule != rule)
            {
                conflicts.Add((i, new(a.Header, [
                    new($"変更前　CSV {i + 1} 列目" + (a.Origin == Origin.Candidate ? "（承認待ち）" : ""), a.Rule),
                    new("変更後　辞書の設定", rule)])));
            }
            result[i] = new(a.Header, rule, Origin.Group);
        }
        if (Resolve(conflicts, choose) is not { } answers) return null;
        for (int i = 0; i < conflicts.Count; i++)
            if (answers[i] == 0) result[conflicts[i].Index] = current[conflicts[i].Index];
        return result;
    }

    public MaskingGroup? Merge(IReadOnlyList<Assignment> current, ChooseRule choose)
    {
        Validate();
        var entries = Entries.ToList();
        var conflicts = new List<(int Index, GroupConflict Item)>();
        var byHeader = Entries.Select((e, i) => (e.Header, i)).ToDictionary(x => x.Header, x => x.i, StringComparer.Ordinal);
        var confirmed = current.Select((a, i) => (Item: a, Column: i + 1))
            .Where(x => x.Item.Origin != Origin.Candidate && x.Item.Rule.Method != Method.Unset);
        foreach (var batch in confirmed.GroupBy(x => x.Item.Header, StringComparer.Ordinal))
        {
            bool exists = byHeader.TryGetValue(batch.Key, out int index);
            var options = new List<RuleOption>();
            if (exists) options.Add(new("変更前　辞書の設定", entries[index].ToRule()));
            foreach (var x in batch)
            {
                if (x.Item.Rule.Error is { } error) throw new UserError($"{x.Column} 列目：{error}");
                if (options.Any(o => o.Rule == x.Item.Rule)) continue;
                options.Add(new($"{(exists ? "変更後　" : "")}CSV {x.Column} 列目", x.Item.Rule));
            }

            if (!exists)
            {
                index = entries.Count;
                entries.Add(GroupEntry.From(batch.Key, options[0].Rule));
            }
            if (options.Count > 1) conflicts.Add((index, new(batch.Key, options.ToArray(), exists)));
        }
        if (Resolve(conflicts, choose) is not { } answers) return null;
        for (int i = 0; i < conflicts.Count; i++)
        {
            var (index, item) = conflicts[i];
            entries[index] = GroupEntry.From(item.Header, item.Options[answers[i]].Rule);
        }

        if (Entries.SequenceEqual(entries)) return this;
        var updated = this with { Entries = entries.ToArray(), SavedAt = DateTimeOffset.UtcNow };
        updated.Validate();
        return updated;
    }
}
