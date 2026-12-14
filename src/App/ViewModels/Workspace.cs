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

    public static string Caption(this PersonalCategory category) => category switch
    {
        PersonalCategory.Direct => "直接識別子", PersonalCategory.Indirect => "間接識別子", _ => "機微情報"
    };

    public static string Caption(this MatchMode match) => match == MatchMode.Exact ? "完全一致" : "部分一致";

    public static string Symbol(this PersonalCategory category) => category switch
    {
        PersonalCategory.Direct => "●", PersonalCategory.Indirect => "■", _ => "▲"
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
            Method.HmacSha256 => "起動中の共通鍵（鍵は保存されません）",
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
    public string? Example => example;
    public string Before => Labels.Cell(example);
    public string After => Transform(example);
    public string MethodName => setting.Rule.Method.Caption();
    public string Parameter => setting.Rule.Describe();
    public bool Pending { get; } = setting.Error != null;
    public bool Candidate => setting.Origin == Origin.Candidate;
    public bool Keep => setting.Rule.Method == Method.Keep;
    public string Status => setting.Origin switch
    {
        Origin.Candidate => "承認待ち",
        Origin.New => "新規",
        Origin.Conflict => "重複・競合",
        Origin.Exact => "復元済み",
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
    public bool Dirty { get; private set; }
    public bool Loaded => Data != null;
    public int Pending => Fields.Count(f => f.Pending);
    public int Candidates => Fields.Count(f => f.Candidate);
    public int Kept => Fields.Count(f => f.Keep);
    public bool Ready => Loaded && Pending == 0;
    public string FileName => Path.GetFileName(Data?.Path) ?? "";
    public string FileDetails => Data == null ? "" :
        $"{Data.Rows:N0} 行  /  {Fields.Length:N0} 列     {Data.Encoding.Caption()}  ·  {(Data.MixedEndings ? "改行混在" : Data.FirstEnding.Caption())}";
    public string SampleLabel => $"先頭 {Data?.Sample.Length:N0} 行";
    public string Summary => $"設定済み {Fields.Length - Pending:N0} / {Fields.Length:N0} 列　保持 {Kept:N0} 列";
    public string Remaining => $"未設定 {Pending:N0}";
    public string Applied => (Active == null ? "新規レイアウト" : Active.Name) + (Dirty ? "  ● 未保存" : "");
    public string ApproveText => $"候補を承認 ({Candidates})";

    public void Load(Preview preview, Layout? exact = null)
    {
        Data = preview;
        Active = exact;
        Dirty = false;
        Rebuild(exact == null ? Mapping.Empty(preview.Headers) : Mapping.Apply(exact, preview.Headers));
    }

    public void Close()
    {
        Data = null;
        Fields = [];
        Active = null;
        Dirty = false;
        Changed();
    }

    public void Apply(Layout layout)
    {
        Active = layout.Matches(Data!.Headers) ? layout : null;
        Dirty = Active == null;
        Rebuild(Mapping.Apply(layout, Data.Headers));
    }

    public void Assign(IEnumerable<FieldView> selection, Rule rule)
    {
        var plan = Plan();
        foreach (var field in selection)
            plan[field.Number - 1] = new Assignment(field.Setting.Header, rule, Origin.Manual);
        Dirty = true;
        Rebuild(plan);
    }

    public void Approve()
    {
        Dirty = true;
        Rebuild(Fields.Select(f => f.Setting.Approve()).ToArray());
    }

    public void Attach(Layout? layout)
    {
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
        var first = Data!.Sample.FirstOrDefault();
        Fields = plan.Select((a, i) => new FieldView(i, a, first?[i], Key)).ToArray();
        foreach (var field in Fields) field.MarkPersonal(_names);
        Changed();
    }

    public Assignment[] Plan() => Fields.Select(f => f.Setting).ToArray();
}
