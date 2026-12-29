using System.Text.Json.Serialization;

namespace StandardCsvAnonymize.Core;

// No file paths, samples, column positions or session keys belong in a shared group.
public sealed record GroupEntry(string Header, Method Method, Parameters Parameters, string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] HeaderMatch Match = HeaderMatch.Exact)
{
    public Rule ToRule() => new(Method, Parameters, Reason);
    internal static GroupEntry From(string header, Rule rule) => new(header, rule.Method, rule.Parameters, rule.Reason);
}

public sealed record RuleOption(string Source, Rule Rule, GroupEntry? Condition = null);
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
        var seen = new HashSet<(HeaderMatch, string)>();
        for (int i = 0; i < Entries.Length; i++)
        {
            var entry = Entries[i];
            if (entry == null || !Layout.IsValidHeader(entry.Header) || !Enum.IsDefined(entry.Match))
                throw new UserError($"辞書の {i + 1} 項目目のヘッダーまたは一致方法が不正です。");
            if (!seen.Add((entry.Match, entry.Header)))
                throw new UserError($"辞書の {i + 1} 項目目のヘッダーと一致方法が重複しています。");
            if (entry.ToRule().Error is { } error)
                throw new UserError($"辞書の {i + 1} 項目目：{error}");
        }
    }

    public GroupResolution Review(IEnumerable<string> headers)
    {
        Validate();
        return new(this, headers.ToArray());
    }

    public GroupMatch Match(IEnumerable<string> headers) => Review(headers).Summary;

    public Assignment[]? Apply(IReadOnlyList<Assignment> current, ChooseRule choose) =>
        Review(current.Select(a => a.Header)).Apply(current, choose);

    private MaskingGroup Updated(GroupEntry[] entries)
    {
        if (Entries.SequenceEqual(entries)) return this;
        var updated = this with { Entries = entries, SavedAt = DateTimeOffset.UtcNow };
        updated.Validate();
        return updated;
    }

    private int IndexOf(GroupEntry original) => Array.IndexOf(Entries, original) is >= 0 and var index
        ? index : throw new UserError("編集対象が見つかりません。辞書を選び直してください。");

    public MaskingGroup SaveEntry(GroupEntry entry, GroupEntry? original = null)
    {
        if (original == null) return Updated([.. Entries, entry]);
        var entries = Entries.ToArray();
        entries[IndexOf(original)] = entry;
        return Updated(entries);
    }

    private static HashSet<GroupEntry> Selection(IReadOnlyCollection<GroupEntry> originals)
    {
        var selected = originals.ToHashSet();
        if (selected.Count == 0 || selected.Count != originals.Count)
            throw new UserError("対象の項目を選び直してください。");
        return selected;
    }

    public MaskingGroup EditEntries(IReadOnlyCollection<GroupEntry> originals, RuleEdit edit, HeaderMatch? match = null)
    {
        var selected = Selection(originals);
        var entries = Entries.ToArray();
        for (int i = 0; i < entries.Length; i++)
        {
            var original = entries[i];
            if (!selected.Remove(original)) continue;
            var rule = edit.Apply(original.ToRule());
            entries[i] = original with
            {
                Match = match ?? original.Match,
                Method = rule.Method, Parameters = rule.Parameters, Reason = rule.Reason
            };
        }
        if (selected.Count > 0) throw new UserError("編集対象が変更されました。辞書を選び直してください。");
        return Updated(entries);
    }

    public MaskingGroup RemoveEntry(GroupEntry original) => RemoveEntries([original]);

    public MaskingGroup RemoveEntries(IReadOnlyCollection<GroupEntry> originals)
    {
        var selected = Selection(originals);
        var remaining = Entries.Where(entry => !selected.Remove(entry)).ToArray();
        if (selected.Count != 0) throw new UserError("削除対象が変更されました。辞書を選び直してください。");
        return Updated(remaining);
    }

    // Batch decisions cover this operation only, including earlier individual choices.
    // A new duplicate has no "before", and two different replacements have no single "after".
    internal static int[]? Resolve(List<(int Index, GroupConflict Item)> conflicts, ChooseRule choose)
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

    // A change from one CSV is scoped to the literal header. Never change a broad
    // condition, and do not shadow it with an identical exact match.
    public MaskingGroup? Merge(IReadOnlyList<Assignment> current, ChooseRule choose, bool maskedOnly = false)
    {
        Validate();
        var matcher = new GroupMatcher(Entries);
        var exact = Entries.Select((e, i) => (Entry: e, Index: i)).Where(x => x.Entry.Match == HeaderMatch.Exact)
            .ToDictionary(x => x.Entry.Header, x => x.Index, StringComparer.Ordinal);
        var conflicts = new List<(int Index, GroupConflict Item)>();
        var changes = new List<(string Header, RuleOption[] Options)>();
        var confirmed = current.Select((a, i) => (Item: a, Column: i + 1))
            .Where(x => x.Item.Origin != Origin.Candidate && x.Item.Rule.Method != Method.Unset &&
                (!maskedOnly || x.Item.Rule.Method != Method.Keep));
        foreach (var batch in confirmed.GroupBy(x => x.Item.Header, StringComparer.Ordinal))
        {
            var existing = matcher.Find(batch.Key);
            bool isPattern = existing != null && existing.Match != HeaderMatch.Exact;
            var options = new List<RuleOption>();
            if (existing != null) options.Add(new("変更前　辞書の設定", existing.ToRule(), existing));
            foreach (var x in batch)
            {
                if (x.Item.Rule.Error is { } error) throw new UserError($"{x.Column} 列目：{error}");
                if (options.Any(o => o.Rule == x.Item.Rule)) continue;
                string prefix = existing == null ? "" : "変更後　";
                string note = isPattern ? "（完全一致で追加）" : "";
                options.Add(new($"{prefix}CSV {x.Column} 列目{note}", x.Item.Rule));
            }
            if (existing != null && options.Count == 1) continue;
            var choices = options.ToArray();
            if (choices.Length > 1)
                conflicts.Add((changes.Count, new(batch.Key, choices, existing != null)));
            changes.Add((batch.Key, choices));
        }
        if (Resolve(conflicts, choose) is not { } answers) return null;
        var selected = new int[changes.Count];
        for (int i = 0; i < conflicts.Count; i++) selected[conflicts[i].Index] = answers[i];
        var entries = Entries.ToList();
        for (int i = 0; i < changes.Count; i++)
        {
            var (header, options) = changes[i];
            var choice = options[selected[i]];
            if (choice.Condition != null) continue;
            var entry = GroupEntry.From(header, choice.Rule);
            if (exact.TryGetValue(header, out int index)) entries[index] = entry;
            else entries.Add(entry);
        }
        return Updated(entries.ToArray());
    }
}
