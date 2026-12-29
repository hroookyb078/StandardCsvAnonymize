using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.App;

public partial class DictionaryEntryEditor : UserControl
{
    private HashSet<(HeaderMatch, string)> _conditions = [];
    private bool _loading;
    private int _revision;
    private int _valueRevision;
    private readonly HashSet<HeaderMatch> _blockedMatches = [];
    private HeaderMatch? _commonMatch;
    private bool _duplicateTerms;
    private HeaderMatch? BatchMatch => BatchMatchChoice.SelectedValue is HeaderMatch m && Enum.IsDefined(m) ? m : null;
    internal MaskingGroup? Group { get; private set; }
    internal GroupEntry? Original { get; private set; }
    private GroupEntry[] _batch = [];
    internal bool IsBatch => _batch.Length > 1;
    internal bool HasDraft { get; private set; }
    internal event Action? DraftChanged;
    internal event Action? Canceled;
    internal event Action<GroupEntry>? SaveRequested;
    internal event Action<GroupEntry[], RuleEdit, HeaderMatch?>? BatchSaveRequested;

    public DictionaryEntryEditor()
    {
        InitializeComponent();
        Editor.ConfigureForSavedRules(allowUnset: false);
        // Let an open drop-down or IME handle Esc before canceling an edit.
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            Canceled?.Invoke();
        };
        var matches = Enum.GetValues<HeaderMatch>().Select(m => new Choice<HeaderMatch>(m, m.Caption())).ToArray();
        MatchChoice.ItemsSource = matches;
        BatchMatchChoice.ItemsSource = matches.Prepend(new Choice<HeaderMatch>((HeaderMatch)(-1), "変更しない"));
        BatchMatchChoice.SelectionChanged += (_, _) => Refresh();
        Term.TextChanged += (_, _) => Refresh();
        MatchChoice.SelectionChanged += (_, _) => Refresh();
        Editor.DraftChanged += Refresh;
        Example.TextChanged += (_, _) => RefreshCondition();
        ValueExample.TextChanged += (_, _) => RefreshConversion();
        ValueExample.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (TryMethod.IsEnabled) TryConversion(TryMethod, e);
        };
        Example.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (TryMatch.IsEnabled) TryCondition(TryMatch, e);
        };
    }

    internal void Start(MaskingGroup group, GroupEntry? original, SessionKey key)
    {
        _loading = true;
        _batch = [];
        ConditionFields.Visibility = TryPanel.Visibility = Visibility.Visible;
        BatchCondition.Visibility = Visibility.Collapsed;
        if (!ReferenceEquals(Group, group) || _conditions.Count != group.Entries.Length)
            _conditions = group.Entries.Select(e => (e.Match, e.Header)).ToHashSet();
        Group = group;
        Original = original;
        Heading.Text = original == null ? "項目を追加" : "項目を編集";
        Save.Content = original == null ? "追加して保存" : "変更を保存";
        Term.Text = original?.Header ?? "";
        ClearTrials();
        MatchChoice.SelectedValue = original?.Match ?? HeaderMatch.Exact;
        Editor.EditSavedRule(original?.ToRule() ?? Rule.Unset, key);
        _loading = false;
        Visibility = Visibility.Visible;
        Refresh();
        Scroll.ScrollToTop();
    }

    internal void StartBatch(MaskingGroup group, GroupEntry[] originals, SessionKey key)
    {
        _loading = true;
        if (!ReferenceEquals(Group, group)) _conditions.Clear();
        Group = group;
        Original = null;
        _batch = originals;
        BatchCondition.Visibility = Visibility.Visible;
        BatchMatchChoice.SelectedIndex = 0;
        var selected = originals.ToHashSet();
        var terms = originals.Select(e => e.Header).ToHashSet(StringComparer.Ordinal);
        _commonMatch = originals.All(e => e.Match == originals[0].Match) ? originals[0].Match : null;
        _duplicateTerms = terms.Count != originals.Length;
        _blockedMatches.Clear();
        foreach (var entry in group.Entries)
            if (terms.Contains(entry.Header) && !selected.Contains(entry)) _blockedMatches.Add(entry.Match);
        Heading.Text = "一括編集";
        Save.Content = $"{originals.Length:N0} 項目を保存";
        ConditionFields.Visibility = TryPanel.Visibility = Visibility.Collapsed;
        Term.Clear();
        ClearTrials();
        Editor.EditSavedRules(originals.Select(e => e.ToRule()).ToArray(), key);
        _loading = false;
        Visibility = Visibility.Visible;
        Refresh();
        Scroll.ScrollToTop();
    }

    internal void End()
    {
        if (Group == null) return;
        _loading = true;
        Group = null;
        Original = null;
        _batch = [];
        _conditions.Clear();
        ClearTrials();
        Term.Clear();
        Editor.EditSavedRule(Rule.Unset, Editor.Session);
        _loading = false;
        HasDraft = false;
        Visibility = Visibility.Collapsed;
        DraftChanged?.Invoke();
    }

    internal void FocusHeader()
    {
        Scroll.ScrollToTop();
        if (IsBatch)
        {
            BatchMatchChoice.Focus();
            return;
        }
        Term.Focus();
        Term.SelectAll();
    }

    private GroupEntry Draft()
    {
        var rule = Editor.CurrentRule;
        return new(Term.Text, rule.Method, rule.Parameters, rule.Reason,
            MatchChoice.SelectedValue as HeaderMatch? ?? (HeaderMatch)(-1));
    }

    private string? ValidateEntry(GroupEntry draft)
    {
        if (!Layout.IsValidHeader(draft.Header))
            return $"空白だけにせず、語句を1～{Layout.MaxHeaderLength:N0}文字で入力してください。";
        if (!Enum.IsDefined(draft.Match)) return "一致方法を選択してください。";
        if ((Original?.Header != draft.Header || Original.Match != draft.Match) && _conditions.Contains((draft.Match, draft.Header)))
            return "この語句と一致方法は登録済みです。該当する項目を編集してください。";
        if (Editor.ValidationError != null) return Editor.ValidationError;
        if (Editor.ContainsSessionKey(draft.Header))
            return "秘密鍵を辞書に保存できません。入力内容を確認してください。";
        return null;
    }

    private string? BatchError()
    {
        if (BatchMatch is { } match)
        {
            if (_duplicateTerms) return "選択した項目に同じ語句があります。語句ごとに 1 項目だけ選んでください。";
            if (_blockedMatches.Contains(match)) return "同じ語句と一致方法が選択外の項目にあります。重複する項目を確認してください。";
        }
        return Editor.ValidationError;
    }

    private void Refresh()
    {
        if (_loading || Group == null) return;
        var draft = Draft();
        MatchHelp.Text = IsBatch ? $"{_batch.Length:N0} 項目を選択中　語句は維持" +
            (BatchMatch == null ? $"（現在の一致方法は{_commonMatch?.Caption() ?? "混在"}）" : "") : draft.Match switch
        {
            HeaderMatch.Prefix => "この語句で始まるヘッダーに適用します。",
            HeaderMatch.Suffix => "この語句で終わるヘッダーに適用します。",
            HeaderMatch.Contains => "この語句を含むヘッダーに適用します。",
            _ => "この語句と同じヘッダーだけに適用します。"
        };
        string? error = IsBatch ? BatchError() : ValidateEntry(draft);
        HasDraft = IsBatch ? Editor.SavedChanges || BatchMatch != null && BatchMatch != _commonMatch : Original == null
            ? draft.Header.Length != 0 || draft.Match != HeaderMatch.Exact || draft.ToRule() != Rule.Unset
            : draft != Original;
        ChangedLabel.Visibility = HasDraft ? Visibility.Visible : Visibility.Collapsed;
        Save.IsEnabled = error == null && HasDraft;
        Save.ToolTip = error ?? (!HasDraft ? "変更はありません。" : "辞書に保存します（Ctrl+S）");
        RefreshCondition();
        RefreshConversion();
        Message.Text = error ?? (draft.Method == Method.Keep ? "「保持」は元の値をそのまま出力します。" : "");
        Message.Visibility = Message.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        DraftChanged?.Invoke();
    }

    internal void ClearTrials()
    {
        _revision++;
        _valueRevision++;
        Example.Clear();
        ValueExample.Clear();
        Result.Text = MethodResult.Text = "";
        if (!_loading && Group != null)
        {
            RefreshCondition();
            RefreshConversion();
        }
    }

    private void RefreshCondition()
    {
        if (_loading || Group == null) return;
        _revision++;
        Result.Text = "";
        if (Editor.ContainsSessionKey(Example.Text))
        {
            Example.Clear();
            TryMatch.IsEnabled = false;
            Result.Text = "秘密鍵を試行欄に入力しないでください。";
            return;
        }
        TryMatch.IsEnabled = !IsBatch && ValidateEntry(Draft()) == null && Layout.IsValidHeader(Example.Text);
    }

    private void RefreshConversion()
    {
        if (_loading || Group == null) return;
        _valueRevision++;
        MethodResult.Text = "";
        bool pastedKey = Editor.ContainsSessionKey(ValueExample.Text);
        if (pastedKey) ValueExample.Clear();
        string? error = pastedKey ? "秘密鍵を試行欄に入力しないでください。" :
            Editor.ValidationError ?? (Editor.CurrentRule.Method == Method.Unset ? "処理方法を選択してください。" : null);
        TryMethod.IsEnabled = error == null;
        TryMethod.ToolTip = error ?? "現在の処理方法で変換します（Enter）。辞書や CSV は変更しません。";
        if (pastedKey) MethodResult.Text = error;
    }

    private async void TryConversion(object sender, RoutedEventArgs e)
    {
        if (Group == null || !TryMethod.IsEnabled) return;
        int revision = _valueRevision;
        var rule = Editor.CurrentRule;
        var input = ValueExample.Text;
        var key = Editor.Session;
        TryMethod.IsEnabled = false;
        string result;
        try
        {
            // Use the CSV transformation, including its empty-value policy and in-memory session key.
            var value = await Task.Run(() => rule.Compile(key)(input));
            result = "変換後　" + Labels.Cell(value);
        }
        catch (Exception ex) { result = MainWindow.Explain(ex); }
        if (revision != _valueRevision) return;
        TryMethod.IsEnabled = true;
        MethodResult.Text = result;
        MethodResult.BringIntoView();
    }

    internal void Failure(string text)
    {
        Message.Text = text;
        Message.Visibility = Visibility.Visible;
    }

    internal void RequestSave()
    {
        if (Group == null || !Save.IsEnabled) return;
        if (IsBatch) BatchSaveRequested?.Invoke(_batch, Editor.SavedEdit, BatchMatch);
        else SaveRequested?.Invoke(Draft());
    }

    private async void TryCondition(object sender, RoutedEventArgs e)
    {
        if (Group is not { } group || !TryMatch.IsEnabled) return;
        int revision = _revision;
        var draft = Draft();
        var original = Original;
        var header = Example.Text;
        TryMatch.IsEnabled = false;
        string description;
        try
        {
            var match = await Task.Run(() => group.SaveEntry(draft, original).Review([header]).Hits.SingleOrDefault());
            description = match == null ? "一致する条件はありません。" :
                (match.Entry == draft ? "この項目を適用" : "別の項目を適用") +
                $"　{match.Entry.ConditionLabel()} → {match.Entry.Method.Caption()}";
        }
        catch (Exception ex) { description = MainWindow.Explain(ex); }
        if (revision != _revision) return;
        TryMatch.IsEnabled = true;
        Result.Text = description;
        Result.BringIntoView();
    }

    private void Commit(object sender, RoutedEventArgs e) => RequestSave();
    private void CancelEdit(object sender, RoutedEventArgs e) => Canceled?.Invoke();
}
