namespace StandardCsvAnonymize.Core;

// No file paths, samples, column positions or session keys belong in a shared group.
public sealed record GroupEntry(string Header, Method Method, Parameters Parameters)
{
    public Rule ToRule() => new(Method, Parameters);
}

public sealed record RuleOption(string Source, Rule Rule);
public sealed record GroupConflict(string Header, RuleOption[] Options);
public sealed record GroupMatch(int Columns, int Kept, int Duplicates);
public delegate int? ChooseRule(GroupConflict conflict);

public sealed record MaskingGroup(int SchemaVersion, string Name, DateTimeOffset SavedAt, GroupEntry[] Entries)
{
    public static MaskingGroup Create(string name) => new(1, name, DateTimeOffset.UtcNow, []);

    public void Validate()
    {
        if (SchemaVersion != 1 || SavedAt == default || Entries is not { Length: <= 50000 })
            throw new UserError("グループのバージョン、日時または項目数が不正です。上限は50,000項目です。");
        Layout.ValidateName(Name, "グループ");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < Entries.Length; i++)
        {
            var entry = Entries[i];
            if (entry == null || !Layout.IsValidHeader(entry.Header) || !seen.Add(entry.Header))
                throw new UserError($"グループの {i + 1} 項目目のヘッダーが不正または重複しています。");
            if (entry.ToRule().Error is { } error)
                throw new UserError($"グループの {i + 1} 項目目：{error}");
        }
    }

    public GroupMatch Match(IEnumerable<string> headers)
    {
        var map = Entries.ToDictionary(e => e.Header, StringComparer.Ordinal);
        var matched = headers.Where(map.ContainsKey).ToArray();
        int duplicates = matched.GroupBy(h => h, StringComparer.Ordinal).Where(g => g.Count() > 1).Sum(g => g.Count());
        return new(matched.Length, matched.Count(h => map[h].Method == Method.Keep), duplicates);
    }

    // Return a new plan only after every conflict has been resolved. Cancellation is all-or-nothing.
    public Assignment[]? Apply(IReadOnlyList<Assignment> current, ChooseRule choose)
    {
        Validate();
        var rules = Entries.ToDictionary(e => e.Header, e => e.ToRule(), StringComparer.Ordinal);
        var duplicates = current.GroupBy(a => a.Header, StringComparer.Ordinal)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var result = current.ToArray();
        for (int i = 0; i < result.Length; i++)
        {
            var a = current[i];
            if (!rules.TryGetValue(a.Header, out var rule) || rule == a.Rule && a.Origin != Origin.Candidate) continue;
            if (duplicates.Contains(a.Header) || a.Rule.Method != Method.Unset && a.Rule != rule)
            {
                int? resolution = choose(new(a.Header, [
                    new($"変更前　CSV {i + 1} 列目" + (a.Origin == Origin.Candidate ? "（承認待ち）" : ""), a.Rule),
                    new("変更後　グループの設定", rule)]));
                if (resolution == null) return null;
                if (resolution == 0) continue;
                if (resolution != 1) throw new UserError("適用する設定を選択してください。");
            }
            result[i] = new(a.Header, rule, Origin.Group);
        }
        return result;
    }

    public MaskingGroup? Merge(IReadOnlyList<Assignment> current, ChooseRule choose)
    {
        Validate();
        var entries = Entries.ToList();
        var byHeader = Entries.Select((e, i) => (e.Header, i)).ToDictionary(x => x.Header, x => x.i, StringComparer.Ordinal);
        var confirmed = current.Select((a, i) => (Item: a, Column: i + 1))
            .Where(x => x.Item.Origin != Origin.Candidate && x.Item.Rule.Method != Method.Unset);
        foreach (var batch in confirmed.GroupBy(x => x.Item.Header, StringComparer.Ordinal))
        {
            bool exists = byHeader.TryGetValue(batch.Key, out int index);
            var options = new List<RuleOption>();
            if (exists) options.Add(new("変更前　グループの設定", entries[index].ToRule()));
            foreach (var x in batch)
            {
                if (x.Item.Rule.Error is { } error) throw new UserError($"{x.Column} 列目：{error}");
                if (options.Any(o => o.Rule == x.Item.Rule)) continue;
                options.Add(new($"{(exists ? "変更後　" : "")}CSV {x.Column} 列目", x.Item.Rule));
            }

            int? selection = options.Count == 1 ? 0 : choose(new(batch.Key, options.ToArray()));
            if (selection == null) return null;
            if (selection < 0 || selection >= options.Count) throw new UserError("保存する設定を選択してください。");
            var picked = options[selection.Value].Rule;
            var entry = new GroupEntry(batch.Key, picked.Method, picked.Parameters);
            if (exists) entries[index] = entry;
            else entries.Add(entry);
        }

        if (Entries.SequenceEqual(entries)) return this;
        var updated = this with { Entries = entries.ToArray(), SavedAt = DateTimeOffset.UtcNow };
        updated.Validate();
        return updated;
    }
}
