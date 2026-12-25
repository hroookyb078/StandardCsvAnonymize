using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.App;

public partial class RuleEditor : UserControl
{
    private bool _loading = true;
    private FieldView? _first;
    private Rule _rule = Rule.Unset;
    private Rule? _originalEntry;
    private bool _allowUnset;
    internal Rule CurrentRule => _rule;
    internal string? ValidationError { get; private set; }
    private bool _methodEdited;
    private bool _mixedMethods;
    private bool _mixedReasons;
    internal RuleEdit SavedEdit => new(_rule, _methodEdited, ReasonEdited);
    internal bool SavedChanges => _originalEntry != null &&
        ((_methodEdited && (_mixedMethods || _originalEntry.Method != _rule.Method ||
            _originalEntry.Parameters != _rule.Parameters)) ||
         (ReasonEdited && (_mixedReasons || _originalEntry.Reason != _rule.Reason)));
    private int _hmacMaximum;
    internal bool ReasonEdited { get; private set; }
    private bool ReasonOnly => _originalEntry == null && ReasonEdited && !_methodEdited;
    internal SessionKey Session { get; set; } = null!;
    internal bool KeyChanged => !string.Equals(Secret.Text, Session.Reveal(), StringComparison.OrdinalIgnoreCase);

    internal void ClearSecret()
    {
        _loading = true;
        Secret.Clear();
    }
    public bool HasDraft { get; private set; }
    public event Action<Rule>? Submitted;
    internal event Action<string?>? ReasonSubmitted;
    public event Action? DraftChanged;
    public event Action? RevertRequested;

    public RuleEditor()
    {
        InitializeComponent();
        Reason.MaxLength = Rule.MaxReasonLength;
        DatePrecision.ItemsSource = Enum.GetValues<DateUnit>().Select(x => new Choice<DateUnit>(x, x.Caption()));
        AddressPrecision.ItemsSource = Enum.GetValues<AddressLevel>().Select(x => new Choice<AddressLevel>(x, x.Caption()));
        RoundMode.ItemsSource = Enum.GetValues<Rounding>().Select(x => new Choice<Rounding>(x, x.Caption()));
        HmacEncoding.ItemsSource = Enum.GetValues<HmacFormat>().Select(x => new Choice<HmacFormat>(x, x.Caption()));
        Methods.ItemsSource = Enum.GetValues<Method>().Select(m => new Choice<Method>(m, m.Caption()));
        SelectFields([]);
    }

    public void SelectFields(FieldView[] selected)
    {
        _loading = true;
        _first = selected.FirstOrDefault();
        IsEnabled = _first != null;
        Title.Text = selected.Length switch
        {
            0 => "列を選択",
            1 => $"{_first!.Number}.  {_first.Header}",
            _ => $"{selected.Length} 列を一括設定"
        };
        Title.ToolTip = Title.Text;
        OriginText.Text = selected.Length switch
        {
            0 => "左の一覧から設定する列を選んでください。",
            1 => _first!.Status + (_first.Candidate ? "　処理方法の反映で承認します。理由だけの変更は承認に含みません。" : ""),
            _ => "選択した全列に同じ処理を適用します。"
        };
        Before.Text = _first?.Before ?? "—";
        var current = selected.Length == 1 ? _first!.Setting.Rule : Rule.Unset;
        var reason = _first?.Setting.Rule.Reason;
        _mixedReasons = selected.Any(f => f.Setting.Rule.Reason != reason);
        Reason.Text = _mixedReasons ? "" : reason ?? "";
        _methodEdited = ReasonEdited = false;
        Methods.SelectedValue = current.Method;
        LoadOptions(current.Method, current.Parameters);
        _loading = false;
        HasDraft = false;
        ValidateDraft();
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    internal void ConfigureForSavedRules(bool allowUnset)
    {
        _allowUnset = allowUnset;
        // Management pages scroll their entire form. Even a disabled inner
        // ScrollViewer consumes wheel events over the method and parameters.
        ParametersScroll.Content = null;
        EditorRoot.Children.Remove(ParametersScroll);
        EditorRoot.Children.Add(ContentPanel);
        IsEnabled = true;
        ContentPanel.Margin = new Thickness(0);
        Title.Visibility = OriginText.Visibility = CsvActions.Visibility = Visibility.Collapsed;
        CsvExample.Visibility = HmacExample.Visibility = KeyDetails.Visibility = Visibility.Collapsed;
        HmacUsage.Text = "保存するのは形式と桁数です。秘密鍵は CSV 処理時の共通鍵を使用します。";
        MixedReasons.Text = "理由は項目ごとに異なります。編集しなければ各項目の理由を残します。";
        EraseReason.ToolTip = "選択した項目の理由を消去します。保存時に反映されます。";
    }

    // Do not copy sample values or the current session key into the controls.
    internal void EditSavedRule(Rule initial, SessionKey session) => EditSavedRules([initial], session);

    internal void EditSavedRules(IReadOnlyList<Rule> rules, SessionKey session)
    {
        _loading = true;
        var first = rules.FirstOrDefault() ?? Rule.Unset;
        _mixedMethods = rules.Any(r => r.Method != first.Method || r.Parameters != first.Parameters);
        _mixedReasons = rules.Any(r => r.Reason != first.Reason);
        var initial = (_mixedMethods ? Rule.Unset : first) with { Reason = _mixedReasons ? null : first.Reason };
        _originalEntry = initial;
        Session = session;
        HasDraft = false;
        if (_mixedMethods) Methods.SelectedIndex = -1;
        else Methods.SelectedValue = initial.Method;
        LoadOptions(initial.Method, initial.Parameters);
        if (_mixedMethods) Hint.Text = "処理方法または設定値が異なります。選択しなければ各項目の処理を維持します。";
        Reason.Text = initial.Reason ?? "";
        _methodEdited = ReasonEdited = false;
        _loading = false;
        ValidateDraft();
    }

    // Refresh the examples without reloading controls or losing the user's uncommitted parameters.
    internal void RefreshSample(long number)
    {
        BeforeLabel.Text = number == 0 ? "変換前（データなし）" : $"変換前（{number:N0} 件目）";
        Before.Text = _first?.Before ?? "—";
        ValidateDraft();
    }

    private void LoadOptions(Method method, Parameters p)
    {
        CharacterBox.Visibility = Show(method is Method.MaskCharacters or Method.Partial or Method.ReplaceDigits);
        KeepCounts.Visibility = Show(method == Method.Partial);
        ValueBox.Visibility = Show(method is Method.FixedDate or Method.FixedValue);
        RegexBox.Visibility = Show(method == Method.RegexReplace);
        DateBox.Visibility = Show(method == Method.RoundDate);
        AddressBox.Visibility = Show(method == Method.TrimAddress);
        NumberBox.Visibility = Show(method == Method.RoundNumber);
        KeyBox.Visibility = Show(method == Method.HmacSha256);
        Hint.Visibility = StandardPreview.Visibility = Show(method != Method.HmacSha256);
        Pattern.Text = p.Pattern ?? "";
        Replacement.Text = p.Replacement ?? "";
        DatePrecision.SelectedValue = p.DateUnit ?? DateUnit.Month;
        AddressPrecision.SelectedValue = p.AddressLevel ?? AddressLevel.Prefecture;
        RoundMode.SelectedValue = p.Rounding ?? Rounding.Down;
        Digits.Text = (p.Digits ?? 1).ToString();
        var output = p.Hmac ?? HmacOutput.Default;
        HmacEncoding.SelectedValue = output.Format;
        _hmacMaximum = HmacOutput.Maximum(output.Format);
        HmacLength.Text = output.Length.ToString(CultureInfo.InvariantCulture);
        KeyDetails.IsExpanded = false;
        Secret.Text = _originalEntry == null && method == Method.HmacSha256 ? Session.Reveal() : "";
        ValueLabel.Text = method == Method.FixedDate ? "日付（yyyy/MM/dd）" : "固定値";
        Character.Text = p.Character ?? (method == Method.ReplaceDigits ? "0" : "＊");
        Prefix.Text = (p.Prefix ?? 0).ToString();
        Suffix.Text = (p.Suffix ?? 4).ToString();
        Fixed.Text = p.Value ?? (method == Method.FixedDate ? "2000/01/01" : "");
        IncludeEmpty.IsChecked = p.ReplaceEmpty == true;
        Hint.Text = method switch
        {
            Method.Keep => "元の値をそのまま出力します。個人情報にご注意ください。",
            Method.Blank => "列を残し、すべての値を空欄にします。",
            Method.ReplaceDigits => "全角を含む数字を置換します。数字以外の文字は残ります。",
            Method.MaskCharacters => "絵文字や結合文字は書記素単位で数えます。",
            Method.Partial => "指定部分は元のまま残ります。保持数の合計以下の短い値は全体を伏せます。",
            Method.FixedValue => "固定値はレイアウトや辞書に平文で保存されます。",
            Method.FixedDate => "元の値が日付でない場合も置換します。",
            Method.RegexReplace => @"例：\d+ を *** に置換。$1 でグループを参照できます。一致しない部分は残ります。",
            Method.RoundDate => "西暦の年月日を年初・月初・当日にそろえ、時刻を除きます。判別できないときは出力を中止します。",
            Method.TrimAddress => "先頭の郵便番号と指定範囲より後の部分を削除します。判別できないときは出力を中止します。",
            Method.RoundNumber => "数値ごとに上位の有効桁を残します。例：58歳 → 50歳（上1桁・繰り下げ）。単位や文字は残ります。",
            _ when _allowUnset => "未設定のまま保存できます。CSV の出力前に処理方法を確定してください。",
            _ => _originalEntry == null ? "保持する列も明示的に設定してください。" : "辞書に登録する処理方法を選択してください。"
        };
    }

    private void MethodChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || Methods.SelectedValue is not Method method) return;
        _loading = true;
        LoadOptions(method, new());
        _loading = false;
        Edited(sender, e);
    }

    internal void StartEditing(Method method)
    {
        Methods.SelectedValue = method;
        Control input = method switch
        {
            Method.FixedValue or Method.FixedDate => Fixed,
            Method.RegexReplace => Pattern,
            Method.RoundNumber => Digits,
            Method.RoundDate => DatePrecision,
            Method.TrimAddress => AddressPrecision,
            Method.HmacSha256 => HmacEncoding,
            _ => Character
        };
        input.Focus();
        if (input is TextBox text) text.SelectAll();
    }

    private int OutputLength => int.TryParse(HmacLength.Text, NumberStyles.None,
        CultureInfo.InvariantCulture, out int length) ? length : 0;

    private void HmacFormatChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (HmacEncoding.SelectedValue is not HmacFormat format)
        {
            Edited(sender, e);
            return;
        }
        bool wasFullLength = OutputLength == _hmacMaximum;
        _hmacMaximum = HmacOutput.Maximum(format);
        // Retain a custom length. If it exceeds the new range, ask the user to resolve it.
        _loading = true;
        if (wasFullLength) HmacLength.Text = _hmacMaximum.ToString(CultureInfo.InvariantCulture);
        _loading = false;
        Edited(sender, e);
    }

    private void UseMaxHmacLength(object sender, RoutedEventArgs e) =>
        HmacLength.Text = _hmacMaximum.ToString(CultureInfo.InvariantCulture);

    private Parameters HmacParameters()
    {
        var output = new HmacOutput(HmacEncoding.SelectedValue as HmacFormat? ?? (HmacFormat)(-1), OutputLength);
        MaxHmacLength.Content = $"最大 {_hmacMaximum} 桁";
        HmacHint.Text = output.Format switch
        {
            HmacFormat.Digits => "先頭の 0 や桁数を保つには、文字列として取り込んでください。",
            HmacFormat.Letters => "数字・記号は含みません。照合時は英字の大文字と小文字を区別してください。",
            HmacFormat.Base64 or HmacFormat.Base64Url when output.Length < _hmacMaximum =>
                "短縮時は先頭部分のみを使います。完全な Base64 文字列が必要な場合は最大桁数にしてください。",
            HmacFormat.Base64 => "末尾の = を含みます。先頭が + の場合は表計算ソフトでの扱いにご注意ください。",
            HmacFormat.Base64Url => "記号は - と _ を使い、末尾の = を省きます。",
            _ => $"1～{_hmacMaximum} 桁。短縮時は先頭から指定した桁数を使います。"
        };
        HmacCaution.Visibility = Show(output.Length > 0 && output.Length < _hmacMaximum);
        // Preserve the old empty JSON parameters and equality for an unchanged default.
        return new(Hmac: output == HmacOutput.Default ? null : output);
    }

    private void ParameterKey(object sender, KeyEventArgs e)
    {
        if (_originalEntry == null && e.Key == Key.Enter && e.OriginalSource is TextBox && e.OriginalSource != Reason && Commit.IsEnabled &&
            Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            Apply(sender, e);
        }
    }

    private void Edited(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender == Reason) ReasonEdited = true;
        else _methodEdited = true;
        HasDraft = true;
        ValidateDraft();
        DraftChanged?.Invoke();
    }

    internal bool ContainsSessionKey(string? value) =>
        value is { Length: >= 64 } && value.Contains(Session.Reveal(), StringComparison.OrdinalIgnoreCase);

    private void ValidateDraft()
    {
        var method = Methods.SelectedValue as Method? ?? Method.Unset;
        MixedReasons.Visibility = Show(_mixedReasons && !ReasonEdited);
        EraseReason.IsEnabled = Reason.Text.Length > 0 || (_mixedReasons && !ReasonEdited);
        Commit.Content = ReasonOnly ? "理由のみ反映" : "選択列に反映";
        bool half = Fixed.Text.Any(c => c is >= '･' and <= 'ﾟ');
        bool full = Kana.CanConvert(Fixed.Text);
        WidthHint.Visibility = Show(method == Method.FixedValue && (half || full));
        KanaInfo.Text = half && full ? "全角・半角混在" : half ? "半角カナ" : "全角カナ";
        NarrowKana.Visibility = Show(full);
        _rule = new(method, method switch
        {
            Method.MaskCharacters or Method.ReplaceDigits => new(Character.Text),
            Method.FixedDate or Method.FixedValue => new(Value: Fixed.Text, ReplaceEmpty: IncludeEmpty.IsChecked == true),
            Method.Partial => new(Character.Text, Prefix: int.TryParse(Prefix.Text, out int a) ? a : null,
                Suffix: int.TryParse(Suffix.Text, out int b) ? b : null),
            Method.RegexReplace => new(Pattern: Pattern.Text, Replacement: Replacement.Text),
            Method.RoundDate => new(DateUnit: DatePrecision.SelectedValue as DateUnit?),
            Method.TrimAddress => new(AddressLevel: AddressPrecision.SelectedValue as AddressLevel?),
            Method.RoundNumber => new(Digits: int.TryParse(Digits.Text, out int n) ? n : null,
                Rounding: RoundMode.SelectedValue as Rounding?),
            Method.HmacSha256 => HmacParameters(),
            _ => new Parameters()
        }, string.IsNullOrWhiteSpace(Reason.Text) ? null : Reason.Text);
        if (_originalEntry != null)
        {
            // Preserve optional fields of older rules on a header-only edit.
            if (!_methodEdited) _rule = _originalEntry with { Reason = _rule.Reason };
            if (!ReasonEdited) _rule = _rule with { Reason = _originalEntry.Reason };
        }
        bool incomplete = _allowUnset && method == Method.Unset && _rule.Parameters == Rule.Unset.Parameters;
        bool preserveMethods = _mixedMethods && !_methodEdited;
        string? error = (ReasonOnly || incomplete || preserveMethods) && Rule.ValidReason(_rule.Reason) ? null : _rule.Error;
        var parameters = _rule.Parameters;
        if (_originalEntry != null && (ContainsSessionKey(parameters.Value) ||
            ContainsSessionKey(parameters.Pattern) || ContainsSessionKey(parameters.Replacement)))
            error = "秘密鍵を保存できません。入力内容を確認してください。";
        if (ContainsSessionKey(_rule.Reason) || (Secret.Text.Length == 64 &&
            _rule.Reason?.Contains(Secret.Text, StringComparison.OrdinalIgnoreCase) == true))
            error = "秘密鍵は理由に保存できません。入力内容を確認してください。";
        After.Text = "—";
        if (error == null && ReasonOnly) After.Text = _first?.After ?? "—";
        else if (error == null && _originalEntry == null)
        {
            try
            {
                using var replacement = method == Method.HmacSha256 && KeyChanged ? new SessionKey() : null;
                replacement?.Restore(Secret.Text);
                if (_first?.Example is { } sample)
                    After.Text = Labels.Cell(_rule.Compile(replacement ?? Session)(sample));
            }
            catch (UserError ex)
            {
                After.Text = "変換エラー";
                error = ex.Message;
            }
        }
        ValidationError = error;
        Commit.IsEnabled = error == null;
        Error.Text = error ?? "未反映です。選択変更で破棄されます。";
        Draft.Visibility = Show(HasDraft || (method != Method.Unset && error != null));
    }

    private void ConvertKana(object sender, RoutedEventArgs e)
    {
        string value = Kana.ToHalfWidth(Fixed.Text);
        if (value.Length > Fixed.MaxLength)
        {
            Error.Text = "変換後の固定値が1,024文字を超えます。";
            Draft.Visibility = Visibility.Visible;
            return;
        }
        Fixed.Text = value;
        Fixed.Focus();
        Fixed.CaretIndex = value.Length;
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        // Read the final textbox contents, including any composition committed on focus loss.
        ValidateDraft();
        if (!Commit.IsEnabled) return;
        if (ReasonOnly) ReasonSubmitted?.Invoke(_rule.Reason);
        else Submitted?.Invoke(_rule);
    }

    internal void ApplySimple(Method method)
    {
        Methods.SelectedValue = method;
        _methodEdited = true;
        Apply(this, new RoutedEventArgs());
    }

    private void ClearReason(object sender, RoutedEventArgs e)
    {
        if (Reason.Text.Length > 0) Reason.Clear();
        else Edited(Reason, e);
    }

    private void Clear(object sender, RoutedEventArgs e) => Submitted?.Invoke(Rule.Unset);
    private void Revert(object sender, RoutedEventArgs e) => RevertRequested?.Invoke();
}
