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
    internal MaskingGroup? Group { get; private set; }
    internal GroupEntry? Original { get; private set; }
    internal bool HasDraft { get; private set; }
    internal event Action? DraftChanged;
    internal event Action? Canceled;
    internal event Action<GroupEntry>? SaveRequested;

    public DictionaryEntryEditor()
    {
        InitializeComponent();
        Editor.ConfigureForDictionary();
        // Let an open drop-down or IME handle Esc before canceling an edit.
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            Canceled?.Invoke();
        };
        MatchChoice.ItemsSource = Enum.GetValues<HeaderMatch>().Select(m => new Choice<HeaderMatch>(m, m.Caption()));
        Term.TextChanged += (_, _) => Refresh();
        MatchChoice.SelectionChanged += (_, _) => Refresh();
        Editor.DraftChanged += Refresh;
        Example.TextChanged += (_, _) => Refresh();
        Example.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (TryMatch.IsEnabled) TryCondition(TryMatch, e);
        };
    }

    internal void Start(MaskingGroup group, GroupEntry? original, SessionKey key)
    {
        _loading = true;
        if (!ReferenceEquals(Group, group))
            _conditions = group.Entries.Select(e => (e.Match, e.Header)).ToHashSet();
        Group = group;
        Original = original;
        Heading.Text = original == null ? "項目を追加" : "項目を編集";
        Save.Content = original == null ? "追加して保存" : "変更を保存";
        Term.Text = original?.Header ?? "";
        Example.Clear();
        MatchChoice.SelectedValue = original?.Match ?? HeaderMatch.Exact;
        Editor.EditDictionaryRule(original?.ToRule() ?? Rule.Unset, key);
        _loading = false;
        Visibility = Visibility.Visible;
        Refresh();
        Scroll.ScrollToTop();
    }

    internal void End()
    {
        if (Group == null) return;
        _revision++;
        _loading = true;
        Group = null;
        Original = null;
        _conditions.Clear();
        Example.Clear();
        Result.Text = "";
        Term.Clear();
        Editor.EditDictionaryRule(Rule.Unset, Editor.Session);
        _loading = false;
        HasDraft = false;
        Visibility = Visibility.Collapsed;
        DraftChanged?.Invoke();
    }

    internal void FocusHeader()
    {
        Scroll.ScrollToTop();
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
        var p = draft.Parameters;
        foreach (var value in new[] { draft.Header, p.Value, p.Pattern, p.Replacement, draft.Reason })
            if (value is { Length: >= 64 } && value.Contains(Editor.Session.Reveal(), StringComparison.OrdinalIgnoreCase))
                return "秘密鍵を辞書に保存できません。入力内容を確認してください。";
        return null;
    }

    private void Refresh()
    {
        if (_loading || Group == null) return;
        _revision++;
        Result.Text = "";
        var draft = Draft();
        MatchHelp.Text = draft.Match switch
        {
            HeaderMatch.Prefix => "この語句で始まるヘッダーに適用します。",
            HeaderMatch.Suffix => "この語句で終わるヘッダーに適用します。",
            HeaderMatch.Contains => "この語句を含むヘッダーに適用します。",
            _ => "この語句と同じヘッダーだけに適用します。"
        };
        string? error = ValidateEntry(draft);
        HasDraft = Original == null
            ? draft.Header.Length != 0 || draft.Match != HeaderMatch.Exact || draft.ToRule() != Rule.Unset
            : draft != Original;
        ChangedLabel.Visibility = HasDraft ? Visibility.Visible : Visibility.Collapsed;
        Save.IsEnabled = error == null && HasDraft;
        Save.ToolTip = error ?? (!HasDraft ? "変更はありません。" : "辞書に保存します（Ctrl+S）");
        TryMatch.IsEnabled = error == null && Layout.IsValidHeader(Example.Text);
        Message.Text = error ?? (draft.Method == Method.Keep ? "「保持」は元の値をそのまま出力します。" : "");
        Message.Visibility = Message.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        DraftChanged?.Invoke();
    }

    internal void Failure(string text)
    {
        Message.Text = text;
        Message.Visibility = Visibility.Visible;
    }

    internal void RequestSave()
    {
        if (Group != null && Save.IsEnabled) SaveRequested?.Invoke(Draft());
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
