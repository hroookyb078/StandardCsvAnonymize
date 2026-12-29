using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.App;

public partial class DictionaryPage : UserControl
{
    private sealed record EntryView(GroupEntry Entry)
    {
        public string Header => Labels.Cell(Entry.Header);
        public string MatchLabel => Entry.Match.Caption();
        public string MethodName => Entry.Method.Caption();
        public string Parameter => Entry.ToRule().Describe();
        public string Reason => Labels.Cell(Entry.Reason);
    }

    private string[] _names = [];
    private MaskingGroup? _current;
    private EntryView[] _selection = [];
    private bool _syncing;
    private bool _selecting;
    internal SessionKey Session { private get; set; } = null!;
    internal Func<bool> ConfirmDiscard { private get; set; } = null!;
    internal bool HasDraft => EntryEditor.HasDraft;

    internal event Action<string>? SelectionRequested;
    internal event Action<string[]>? DeleteRequested;
    internal GroupEntry[] SelectedEntries => _selection.Select(v => v.Entry).ToArray();
    internal GroupEntry? SelectedEntry => _selection.Length == 1 ? _selection[0].Entry : null;

    public DictionaryPage()
    {
        InitializeComponent();
        ManagementPanes.Configure(Panes, NamesSplitter, EditorSplitter);
        FilterBar.ConfigureManagement(Search, Entries, dictionary: true);
        FilterBar.Changed += () => { if (!HasDraft) ShowEntries(); };
        List.DeleteRequested += DeleteSelection;
        DeleteButton.Click += (_, _) => DeleteSelection();
        SelectedFiles.RemoveFiles.Click += (_, _) => DeleteSelection();
        AddEntry.Click += (_, _) => StartAdding();
        EditEntry.Click += (_, _) => FocusEntry();
        EntryEditor.Canceled += () => { RevertEntry(); Entries.Focus(); };
        EntryEditor.DraftChanged += UpdateSelection;
        Populate([]);
    }

    internal void Populate(string[] names)
    {
        _names = names;
        if (Find.Text.Length > 0) Find.Clear();
        else ShowNames();
    }

    internal void Display(MaskingGroup? group)
    {
        if (ReferenceEquals(_current, group))
        {
            if (group == null && List.SelectedItems.Count == 1) SyncSelection();
            return;
        }
        if (_current?.Name != group?.Name || group?.Entries.Length < _current?.Entries.Length)
            FilterBar.Reset(notify: false);
        FilterBar.ClearCandidates();
        _current = group;
        if (!HasDraft) EntryEditor.End();
        if (group != null && !List.Items.Contains(group.Name) && Find.Text.Length > 0) Find.Clear();
        else SyncSelection();
        NameLabel.Text = group?.Name ?? "";
        Summary.Text = group == null ? "" :
            $"{group.Entries.Length:N0} 項目　保持 {group.Entries.Count(e => e.Method == Method.Keep):N0} 項目　" +
            $"最終更新 {group.SavedAt.ToLocalTime():yyyy/MM/dd HH:mm}";
        ShowEntries();
    }

    internal void SelectSaved(MaskingGroup group, GroupEntry[] entries)
    {
        EntryEditor.End();
        if (entries.Length == 1 && !entries[0].Header.Contains(Search.Text, StringComparison.OrdinalIgnoreCase))
            Search.Clear();
        Display(group);
        var keys = entries.Select(e => (e.Match, e.Header)).ToHashSet();
        var rows = Entries.Items.Cast<EntryView>().Where(r => keys.Contains((r.Entry.Match, r.Entry.Header))).ToArray();
        if (rows.Length == 0) return;
        Entries.SelectRows(rows);
        Entries.Focus();
    }

    private void FilterNames(object sender, TextChangedEventArgs e) => ShowNames();

    private void ShowNames()
    {
        var names = _names.Where(n => n.Contains(Find.Text, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        _syncing = true;
        try { List.ItemsSource = names; }
        finally { _syncing = false; }
        Count.Text = $"{names.Length:N0} / {_names.Length:N0} 件の辞書";
        NoNames.Text = _names.Length == 0 ? "まだ辞書がありません" : "該当する辞書がありません";
        NoNames.Visibility = names.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SyncSelection();
    }

    internal void SyncSelection()
    {
        var name = _current != null && List.Items.Contains(_current.Name) ? _current.Name : null;
        _syncing = true;
        try { List.SelectOnly(name); }
        finally { _syncing = false; }
        // WPF finishes updating SelectedItems only after a cancelled SelectionChanged returns.
        ShowFileSelection(name == null ? [] : [name]);
    }

    private void ShowFileSelection(string[] selected)
    {
        SelectedFiles.Display("辞書", selected);
        FileDetails.Visibility = FileEditor.Visibility = EditorSplitter.Visibility =
            selected.Length > 1 ? Visibility.Collapsed : Visibility.Visible;
        // Filtering or selecting several files does not switch the CSV dictionary.
        Details.Visibility = selected.Length == 1 ? Visibility.Visible : Visibility.Collapsed;
        Intro.Visibility = selected.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (selected.Length != 1 && !HasDraft)
        {
            ClearRow();
            EntryEditor.End();
        }
        UpdateSelection();
        IntroTitle.Text = _names.Length == 0 ? "最初の辞書を作成しましょう" :
            List.Items.Count == 0 ? "別の辞書名で検索してください" : "辞書を選択してください";
    }

    private void Choose(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (!MayLeave()) { SyncSelection(); return; }
        var selected = List.SelectedItems.Cast<string>().ToArray();
        if (selected.Length > 1 || selected.FirstOrDefault() == _current?.Name) ShowFileSelection(selected);
        else SelectionRequested?.Invoke(selected.FirstOrDefault() ?? "");
    }

    private void DeleteSelection()
    {
        if (HasDraft || List.SelectedItems.Count == 0) return;
        DeleteRequested?.Invoke(List.SelectedItems.Cast<string>().ToArray());
    }

    internal bool Shortcut(Key key, ModifierKeys modifiers) =>
        ManagementPanes.Shortcut(key, modifiers, Find, Search, Entries, FilterBar,
            AddEntry.IsVisible && AddEntry.IsEnabled ? StartAdding : null);

    private void ShowEntries()
    {
        var all = _current?.Entries ?? [];
        _selecting = true;
        try
        {
            _selection = [];
            Entries.UnselectAll();
            Entries.ItemsSource = all.Where(e => FilterBar.Matches(e.Header, e.Method))
                .Select(e => new EntryView(e)).ToArray();
        }
        finally { _selecting = false; }
        if (!HasDraft) EntryEditor.End();
        NoEntries.Visibility = Entries.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoEntries.Text = all.Length == 0
            ? "「項目を追加」でヘッダーの条件と処理方法を登録できます。"
            : "条件に合う項目がありません。";
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        List.Editing = HasDraft;
        EditEntry.IsEnabled = _selection.Length > 0;
        RemoveEntry.IsEnabled = _selection.Length > 0 && !HasDraft;
        RemoveEntry.Content = _selection.Length > 1 ? "一括削除" : "削除";
        FilterBar.IsEnabled = !HasDraft;
        FilterBar.ShowCount(FilteredCount, Entries.Items.Count, _current?.Entries.Length ?? 0, _selection.Length);
        bool editing = EntryEditor.Group != null;
        EditHint.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        EditPrompt.Text = List.SelectedItem == null ? "左の一覧から辞書を選んでください。" :
            "中央で行を選びます。Ctrl・Shift キーで複数選択、Ctrl+A で表示中の全項目を選択できます。「項目を追加」は Ctrl+N でも開けます。";
        Find.IsReadOnly = Search.IsReadOnly = HasDraft;
        DeleteButton.IsEnabled = RenameButton.IsEnabled = CopyButton.IsEnabled =
            ImportButton.IsEnabled = ExportButton.IsEnabled = !HasDraft;
    }

    internal bool MayLeave()
    {
        if (!HasDraft) return true;
        if (!ConfirmDiscard()) return false;
        RevertEntry();
        return true;
    }

    private void RevertEntry()
    {
        if (_current != null && _selection.Length > 1)
            EntryEditor.StartBatch(_current, _selection.Select(v => v.Entry).ToArray(), Session);
        else if (_current != null && SelectedEntry is { } selected)
            EntryEditor.Start(_current, selected, Session);
        else EntryEditor.End();
    }

    private void ClearRow()
    {
        _selecting = true;
        try { Entries.UnselectAll(); _selection = []; }
        finally { _selecting = false; }
    }

    private void StartAdding()
    {
        if (_current == null || !MayLeave()) return;
        ClearRow();
        EntryEditor.Start(_current, null, Session);
        EntryEditor.FocusHeader();
    }

    private void FocusEntry()
    {
        if (_current == null || _selection.Length == 0) return;
        EntryEditor.FocusHeader();
    }

    private void SelectEntry(object sender, SelectionChangedEventArgs e)
    {
        if (_selecting || _current == null) return;
        if (HasDraft && !ConfirmDiscard())
        {
            _selecting = true;
            try { Entries.SelectRows(_selection); }
            finally { _selecting = false; }
            return;
        }
        _selection = Entries.SelectedItems.Cast<EntryView>().ToArray();
        RevertEntry();
    }

    private void OpenEntry(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject target ||
            ItemsControl.ContainerFromElement(Entries, target) is not DataGridRow row || !row.IsSelected) return;
        e.Handled = true;
        FocusEntry();
    }

    private void EntryKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None && RemoveEntry.IsEnabled)
        {
            e.Handled = true;
            if (!e.IsRepeat) RemoveEntry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return;
        }
        if (e.Key is not (Key.Enter or Key.F2) || Keyboard.Modifiers != ModifierKeys.None || _selection.Length == 0) return;
        e.Handled = true;
        FocusEntry();
    }

    private void EntriesResized(object sender, ScrollChangedEventArgs e) =>
        ManagementPanes.FitRuleColumns(e, HeaderColumn, MatchColumn, MethodColumn, ParameterColumn, ReasonColumn);
}
