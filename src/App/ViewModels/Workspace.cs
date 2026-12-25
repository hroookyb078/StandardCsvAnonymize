using System.ComponentModel;
using System.IO;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.App;

public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public static class Labels
{
    public static string Caption(this Method method) => method switch
    {
        Method.Keep => "保持",
        Method.Blank => "空欄化",
        Method.FixedValue => "固定値置換",
        Method.MaskCharacters => "文字数維持",
        Method.ReplaceDigits => "数字置換",
        Method.Partial => "部分マスキング",
        Method.FixedDate => "固定日付",
        Method.RegexReplace => "正規表現置換",
        Method.RoundDate => "日付の丸め",
        Method.TrimAddress => "住所の詳細削除",
        Method.RoundNumber => "数値部分の丸め",
        Method.HmacSha256 => "HMAC-SHA256",
        _ => "未設定"
    };

    public static string Caption(this DateUnit unit) => unit switch
    {
        DateUnit.Year => "年（1月1日）", DateUnit.Month => "月（1日）", _ => "日（時刻を削除）"
    };

    public static string Caption(this AddressLevel level) =>
        level == AddressLevel.Prefecture ? "都道府県まで" : "市区町村まで";

    public static string Caption(this Rounding mode) => mode switch
    {
        Rounding.Down => "繰り下げ", Rounding.Up => "繰り上げ", _ => "四捨五入"
    };

    public static string Caption(this HmacFormat format) => format switch
    {
        HmacFormat.HexLower => "16進数（小文字）",
        HmacFormat.HexUpper => "16進数（大文字）",
        HmacFormat.Digits => "数字のみ（0–9）",
        HmacFormat.Letters => "英字のみ（A–Z、a–z）",
        HmacFormat.UpperLetters => "英大文字のみ（A–Z）",
        HmacFormat.UpperAlphanumeric => "英大文字と数字",
        HmacFormat.Base64 => "Base64",
        HmacFormat.Base64Url => "Base64URL",
        _ => "未対応"
    };

    public static string Describe(this HmacOutput output) => $"{output.Format.Caption()}・{output.Length} 桁";

    public static string Caption(this PersonalCategory category) => category switch
    {
        PersonalCategory.Direct => "直接識別子", PersonalCategory.Indirect => "間接識別子",
        PersonalCategory.Sensitive => "機微情報", _ => "要注意情報"
    };

    public static string Caption(this MatchMode match) => match == MatchMode.Exact ? "完全一致" : "部分一致";

    public static string Caption(this HeaderMatch match) => match switch
    {
        HeaderMatch.Exact => "完全一致",
        HeaderMatch.Prefix => "前方一致",
        HeaderMatch.Suffix => "後方一致",
        HeaderMatch.Contains => "部分一致",
        _ => "未対応"
    };

    public static string ConditionLabel(this GroupEntry entry) => $"{entry.Match.Caption()}「{Cell(entry.Header)}」";

    public static string Symbol(this PersonalCategory category) => category switch
    {
        PersonalCategory.Direct or PersonalCategory.Indirect => "●", _ => "▲"
    };

    public static string Caption(this CsvEncoding code) => code switch
    {
        CsvEncoding.Utf8 => "UTF-8",
        CsvEncoding.Utf8Bom => "UTF-8 (BOM)",
        CsvEncoding.Cp932 => "CP932 (Shift_JIS)",
        _ => "自動判定"
    };

    public static string Caption(this LineEnding ending) => ending switch
    {
        LineEnding.CrLf => "CRLF", LineEnding.Lf => "LF", LineEnding.Cr => "CR", _ => "改行なし"
    };

    public static string Describe(this Rule rule)
    {
        var p = rule.Parameters;
        var empty = p.ReplaceEmpty == true ? "（空欄も置換）" : "";
        return rule.Method switch
        {
            Method.Partial => $"{p.Character}　先頭 {p.Prefix} / 末尾 {p.Suffix} を保持",
            Method.MaskCharacters or Method.ReplaceDigits => p.Character!,
            Method.FixedValue or Method.FixedDate => Cell(p.Value!) + empty,
            Method.RegexReplace => $"{Cell(p.Pattern)} → {Cell(p.Replacement)}",
            Method.RoundDate => p.DateUnit!.Value.Caption(),
            Method.TrimAddress => p.AddressLevel!.Value.Caption(),
            Method.RoundNumber => $"上 {p.Digits} 桁・{p.Rounding!.Value.Caption()}",
            Method.HmacSha256 => (p.Hmac ?? HmacOutput.Default).Describe(),
            _ => "—"
        };
    }

    public static string Cell(string? value)
    {
        if (value == null) return "—";
        if (value.Length == 0) return "（空欄）";
        if (value.Length > 1024)
            value = value[..(char.IsHighSurrogate(value[1023]) ? 1023 : 1024)] + "…";
        return value.Replace("\r\n", " ↵ ").Replace("\n", " ↵ ").Replace("\r", " ↵ ").Replace("\t", " ⇥ ");
    }
}

public sealed class FieldView(int index, Assignment setting, string? example, SessionKey? key = null) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public PersonalTerm? Matched { get; private set; }
    public bool Personal => Matched != null;
    public bool Masked => setting.Rule.Method is not (Method.Unset or Method.Keep);
    public bool MaskConfirmed => Masked && !Pending;
    public bool OrangeMark => !MaskConfirmed && Matched?.Category is PersonalCategory.Indirect or PersonalCategory.Caution;
    public string CandidateMark => Matched == null ? "" : MaskConfirmed ? "●" : Matched.Category.Symbol();
    public string? CandidateHint => Matched == null ? null :
        $"{Matched.Category.Caption()}・{Matched.Name}（{Matched.Match.Caption()}）" +
        (MaskConfirmed ? "　マスキング設定済み" : "　マスキング未設定");
    public void MarkPersonal(PersonalNames names)
    {
        Matched = names.Find(setting.Header);
        PropertyChanged?.Invoke(this, new(null));
    }
    public Assignment Setting => setting;
    public int Number => index + 1;
    public string Header => Labels.Cell(setting.Header);
    public string? Example { get; private set; } = example;
    public string Before => Labels.Cell(Example);
    public string After => Transform(Example);
    internal void ShowExample(string? value)
    {
        Example = value;
        PropertyChanged?.Invoke(this, new(nameof(Before)));
        PropertyChanged?.Invoke(this, new(nameof(After)));
    }
    public string MethodName => setting.Rule.Method.Caption();
    public string MethodHint => (setting.Rule.Method == Method.HmacSha256 ? Parameter + "\n" : "") +
        "クリックまたは Alt+↓ で選択\n← 前のレコード　→ 次のレコード";
    public string Parameter => setting.Rule.Describe();
    public string Reason => Labels.Cell(setting.Rule.Reason);
    public bool Pending { get; } = setting.Error != null;
    public bool Candidate => setting.Origin == Origin.Candidate;
    public bool Keep => setting.Rule.Method == Method.Keep;
    public string Status => setting.Origin switch
    {
        Origin.Candidate => "承認待ち",
        Origin.New => "新規",
        Origin.Conflict => "重複・競合",
        Origin.Exact => "復元済み",
        Origin.Group => "辞書",
        Origin.Approved => "承認済み",
        _ => Pending ? "未設定" : "設定済み"
    };

    private readonly Func<string, string>? _transform = key != null && setting.Rule.Method != Method.Unset
        ? setting.Rule.Compile(key) : null;
    public string Transform(string? input)
    {
        if (input == null || _transform == null) return "—";
        try { return Labels.Cell(_transform(input)); }
        catch (UserError error) { return "変換エラー：" + error.Message; }
    }
}

public sealed record LayoutView(Layout Layout, bool IsMatch)
{
    public string Name => Layout.Name;
    public string Label => (IsMatch ? "一致　" : "流用　") + Name;
    public string Updated => Layout.SavedAt.ToLocalTime().ToString("yyyy/MM/dd HH:mm");
    public int Count => Layout.Columns.Length;
    public override string ToString() => Label;
}

public sealed class Workspace : INotifyPropertyChanged, IDisposable
{
    internal SessionKey Key { get; } = new();
    public void Dispose() => Key.Dispose();
    private PersonalNames _names = new(PersonalNames.Defaults);
    internal PersonalNames Names => _names;
    public void ConfigureNames(PersonalTerm[]? names)
    {
        _names = new(names ?? PersonalNames.Defaults);
        foreach (var field in Fields) field.MarkPersonal(_names);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public Preview? Data { get; private set; }
    public FieldView[] Fields { get; private set; } = [];
    public Layout? Active { get; private set; }
    private string? _savedDictionary;
    public bool Dirty { get; private set; }
    public bool Loaded => Data != null;
    public int Pending => Fields.Count(f => f.Pending);
    public int Candidates => Fields.Count(f => f.Candidate);
    public int Kept => Fields.Count(f => f.Keep);
    public bool Ready => Loaded && Pending == 0;
    // The bounded sample kept for HMAC checks does not limit the field editor.
    // Both the editor and the preview panes use the same per-file page cache.
    internal CsvWindowReader? Reader { get; private set; }
    private string[]? _example;
    public long SampleCount => Data?.Rows ?? 0;
    public long SampleNumber { get; private set; }
    internal void ShowSample(long number, string[] values)
    {
        if (number < 1 || number > SampleCount || values.Length != Fields.Length)
            throw new ArgumentOutOfRangeException(nameof(number));
        SampleNumber = number;
        _example = values;
        for (int i = 0; i < Fields.Length; i++) Fields[i].ShowExample(values[i]);
        PropertyChanged?.Invoke(this, new(nameof(SampleNumber)));
    }
    public string FileName => Path.GetFileName(Data?.Path) ?? "";
    public string FileDetails => Data == null ? "" :
        $"{Data.Rows:N0} 行 / {Fields.Length:N0} 列　{Data.Encoding.Caption()} · {(Data.MixedEndings ? "改行混在" : Data.FirstEnding.Caption())}";
    public string SampleLabel => SampleCount == 0 ? "データ行はありません" :
        $"全 {SampleCount:N0} 件。レコード番号を入力して Enter で移動（Ctrl+G）";
    public string Summary => $"設定済み {Fields.Length - Pending:N0} / {Fields.Length:N0} 列　保持 {Kept:N0} 列";
    public string Remaining => $"未設定 {Pending:N0}";
    public string Applied => (Active == null ? "新規レイアウト" : Active.Name) + (Dirty ? "  ● 未保存" : "");
    public string ApproveText => $"一括承認 ({Candidates})";

    public void Load(Preview preview, Layout? exact = null)
    {
        Data = preview;
        Reader = new CsvWindowReader(preview);
        _example = preview.Sample.FirstOrDefault();
        SampleNumber = SampleCount > 0 ? 1 : 0;
        ResetLayout(exact);
    }

    internal void ResetLayout(Layout? exact = null)
    {
        var headers = Data!.Headers;
        Active = exact;
        _savedDictionary = null;
        Dirty = false;
        Rebuild(exact == null ? Mapping.Empty(headers) : Mapping.Apply(exact, headers));
    }

    public void Close()
    {
        Data = null;
        Reader = null;
        _example = null;
        SampleNumber = 0;
        Fields = [];
        Active = null;
        _savedDictionary = null;
        Dirty = false;
        Changed();
    }

    public void Apply(Layout layout)
    {
        Active = layout.Matches(Data!.Headers) ? layout : null;
        _savedDictionary = null;
        Dirty = Active == null;
        Rebuild(Mapping.Apply(layout, Data.Headers));
    }

    public void UpdateReasons(IEnumerable<FieldView> selection, string? reason)
    {
        var plan = Plan();
        foreach (var field in selection)
            plan[field.Number - 1] = field.Setting with { Rule = field.Setting.Rule with { Reason = reason } };
        if (plan.SequenceEqual(Plan())) return;
        Dirty = true;
        Rebuild(plan);
    }

    public void Assign(IEnumerable<FieldView> selection, Rule rule, bool preserveReasons = false)
    {
        var plan = Plan();
        foreach (var field in selection)
        {
            var next = preserveReasons ? rule with { Reason = field.Setting.Rule.Reason } : rule;
            plan[field.Number - 1] = new Assignment(field.Setting.Header, next, Origin.Manual);
        }
        Dirty = true;
        Rebuild(plan);
    }

    public void ApplyGroup(Assignment[] plan, string dictionaryName)
    {
        if (plan.SequenceEqual(Plan())) return;
        Dirty |= Active != null || Fields.Any(f => f.Setting.Rule.Method != Method.Unset);
        _savedDictionary = Dirty ? null : dictionaryName;
        Rebuild(plan);
    }

    public void GroupSaved(MaskingGroup group)
    {
        if (Active != null || !Dirty || Pending != 0) return;
        if (!CanRestore(group)) return;
        _savedDictionary = group.Name;
        Dirty = false;
        Changed();
    }

    // A different pattern can shadow the one that backed the open CSV. Compare
    // effective rules, not just the literal names of edited dictionary entries.
    private bool CanRestore(MaskingGroup group)
    {
        var applied = Fields.Where(f => f.Setting.Rule != Rule.Unset).ToArray();
        var hits = group.Review(applied.Select(f => f.Setting.Header)).Hits;
        return hits.Count == applied.Length && hits.All(h => applied[h.Column - 1].Setting.Rule == h.Entry.ToRule());
    }

    internal void DictionaryChanged(MaskingGroup group)
    {
        if (_savedDictionary == group.Name && !CanRestore(group)) DictionaryRemoved(group.Name);
    }

    internal void DictionaryRenamed(string oldName, string newName)
    {
        if (_savedDictionary == oldName) _savedDictionary = newName;
    }

    // Preserve the open rules, but prompt before discarding them if their backing file is removed.
    internal void DictionaryRemoved(string name)
    {
        if (_savedDictionary != name) return;
        _savedDictionary = null;
        Dirty = true;
        Changed();
    }

    internal void LibraryFolderChanged()
    {
        if (Active != null || _savedDictionary != null) Attach(null);
    }

    public void Approve()
    {
        Dirty = true;
        Rebuild(Fields.Select(f => f.Setting.Approve()).ToArray());
    }

    public void Attach(Layout? layout)
    {
        _savedDictionary = null;
        Active = layout;
        Dirty = layout == null;
        Changed();
    }

    public void Renamed(Layout layout)
    {
        Active = layout;
        Changed();
    }

    private void Rebuild(Assignment[] plan)
    {
        Fields = plan.Select((a, i) => new FieldView(i, a, _example?[i], Key)).ToArray();
        foreach (var field in Fields) field.MarkPersonal(_names);
        Changed();
    }

    public Assignment[] Plan() => Fields.Select(f => f.Setting).ToArray();
}
