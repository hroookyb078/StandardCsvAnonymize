namespace StandardCsvAnonymize.Core;

public enum CsvEncoding { Auto, Utf8, Utf8Bom, Cp932 }
public enum LineEnding { Auto, CrLf, Lf, Cr }
public enum Origin { Manual, Exact, Candidate, Approved, New, Conflict, Group }

public sealed record Column(int Index, string Header, Method Method, Parameters Parameters, bool? RequiresApproval = null,
    string? Reason = null)
{
    public Rule ToRule() => new(Method, Parameters, Reason);
}

// A mixed selection must not copy an unedited value from the first row.
public sealed record RuleEdit(Rule Value, bool ApplyMethod, bool ApplyReason)
{
    public Rule Apply(Rule original) => (ApplyMethod ? Value : original) with
    {
        Reason = ApplyReason ? Value.Reason : original.Reason
    };
}

public sealed record Layout(int SchemaVersion, Guid Id, string Name, DateTimeOffset SavedAt, Column[] Columns)
{
    public const int MaxColumns = 2048;
    public const int MaxHeaderLength = 1024;

    public void Validate()
    {
        if (SchemaVersion != 1) throw new UserError("未対応の設定バージョンです。");
        ValidateName(Name);
        if (Id == Guid.Empty || SavedAt == default || Columns is not { Length: > 0 and <= MaxColumns })
            throw new UserError("レイアウトの識別子・日時・列数が不正です。");
        for (int i = 0; i < Columns.Length; i++)
        {
            var c = Columns[i];
            if (c is null || c.Index != i || !IsValidHeader(c.Header))
                throw new UserError($"{i + 1} 列目の列位置またはヘッダーが不正です。");
            var rule = c.ToRule();
            if (c.Method == Method.Unset && c.Parameters == Rule.Unset.Parameters &&
                c.RequiresApproval != true && Rule.ValidReason(c.Reason)) continue;
            if (rule.Error is { } error) throw new UserError($"{i + 1} 列目：{error}");
        }
    }

    public static bool IsValidHeader(string? header) =>
        !string.IsNullOrWhiteSpace(header) && header.Length <= MaxHeaderLength && !header.Contains('\0');

    public static void ValidateName(string? name, string kind = "レイアウト")
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80 || name != name.Trim() || name.Any(char.IsControl))
            throw new UserError($"{kind}名は前後の空白・制御文字を除く 1～80 文字で入力してください。");
    }

    public bool Matches(IEnumerable<string> headers) =>
        Columns.Select(c => c.Header).SequenceEqual(headers, StringComparer.Ordinal);

    public Layout EditColumn(int index, Rule rule) => EditColumns([index], new(rule, true, true));

    public Layout EditColumns(IReadOnlyCollection<int> indices, RuleEdit edit)
    {
        if (indices.Count == 0) throw new UserError("編集する列を選択してください。");
        // A layout can have duplicate headers. Only the original position identifies the column.
        var columns = (Column[])Columns.Clone();
        var seen = new HashSet<int>();
        foreach (int index in indices)
        {
            if ((uint)index >= (uint)Columns.Length || !seen.Add(index))
                throw new UserError("編集する列を選び直してください。");
            var original = columns[index];
            var rule = edit.Apply(original.ToRule());
            columns[index] = original with
            {
                Method = rule.Method, Parameters = rule.Parameters, Reason = rule.Reason,
                // Editing a template cannot approve a candidate on behalf of a CSV user.
                RequiresApproval = rule.Method == Method.Unset ? null : original.RequiresApproval
            };
        }
        if (Columns.SequenceEqual(columns)) return this;
        var updated = this with { Columns = columns, SavedAt = DateTimeOffset.UtcNow };
        updated.Validate();
        return updated;
    }
}

public sealed record Assignment(string Header, Rule Rule, Origin Origin)
{
    public string? Error => Origin == Origin.Candidate ? "候補の承認が必要です。" : Rule.Error;
    public Assignment Approve() => Origin == Origin.Candidate ? this with { Origin = Origin.Approved } : this;
}

public static class Mapping
{
    public static Assignment[] Empty(IEnumerable<string> headers) =>
        headers.Select(h => new Assignment(h, Rule.Unset, Origin.Manual)).ToArray();

    public static Assignment[] Apply(Layout layout, IReadOnlyList<string> headers)
    {
        layout.Validate();
        if (layout.Matches(headers))
            return layout.Columns.Select(c => new Assignment(c.Header, c.ToRule(),
                c.Method == Method.Unset ? Origin.Manual :
                c.RequiresApproval == true ? Origin.Candidate : Origin.Exact)).ToArray();

        var source = layout.Columns.ToLookup(c => c.Header, StringComparer.Ordinal);
        var target = headers.ToLookup(h => h, StringComparer.Ordinal);
        return headers.Select(header =>
        {
            var matches = source[header];
            if (target[header].Count() > 1 || matches.Count() > 1)
                return new Assignment(header, Rule.Unset, Origin.Conflict);
            if (!matches.Any())
                return new Assignment(header, Rule.Unset, Origin.New);
            var match = matches.Single();
            return new Assignment(header, match.ToRule(), match.Method == Method.Unset ? Origin.New : Origin.Candidate);
        }).ToArray();
    }

    private static void ValidateHeaders(IReadOnlyList<string> headers, IReadOnlyList<Assignment> settings)
    {
        if (headers.Count == 0 || headers.Count != settings.Count)
            throw new UserError("設定の列数が一致しません。");
        for (int i = 0; i < headers.Count; i++)
        {
            if (headers[i] != settings[i].Header)
                throw new UserError($"{i + 1} 列目の設定が一致しません。");
        }
    }

    // Export requires every column to be confirmed, including explicit Keep rules.
    public static void Validate(IReadOnlyList<string> headers, IReadOnlyList<Assignment> settings)
    {
        ValidateHeaders(headers, settings);
        for (int i = 0; i < headers.Count; i++)
        {
            if (settings[i].Error is { } error)
                throw new UserError($"{i + 1} 列目：{error}");
        }
    }

    public static Layout Create(string name, IReadOnlyList<string> headers, IReadOnlyList<Assignment> settings,
        Guid? id = null)
    {
        ValidateHeaders(headers, settings);
        var layout = new Layout(1, id ?? Guid.NewGuid(), name, DateTimeOffset.UtcNow,
            settings.Select((a, i) => new Column(i, a.Header, a.Rule.Method, a.Rule.Parameters,
                a.Origin == Origin.Candidate ? true : null, a.Rule.Reason)).ToArray());
        layout.Validate();
        return layout;
    }
}
