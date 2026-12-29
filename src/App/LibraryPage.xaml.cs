using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.App;

public partial class LibraryPage : UserControl
{
    public event Action<Layout>? ApplyRequested;
    public event Action<Layout>? DuplicateRequested;
    public event Action<Layout>? RenameRequested;
    public event Action<Layout>? ExportRequested;
    internal event Action<Layout[]>? DeleteRequested;
    public event Action? ImportRequested;
    public event Action? RefreshRequested;

    private sealed record ColumnView(Column Column)
    {
        public int Number => Column.Index + 1;
        public string Header => Labels.Cell(Column.Header);
        public string MethodName => Column.Method.Caption();
        public string Parameter => Column.ToRule().Describe();
        public string Reason => Labels.Cell(Column.Reason);
    }

    private LayoutView[] _all = [];
    private LayoutView? _current;
    private ColumnView[] _rows = [];
    private bool _loaded;
    private bool _syncing;
    private bool _stale;
    private Layout? Selected => _current?.Layout;
    internal SessionKey Session { private get; set; } = null!;
    internal Func<bool> ConfirmDiscard { private get; set; } = null!;
    internal event Action<Layout, int[], RuleEdit>? SaveRequested;
    internal bool HasDraft => _stale || (_rows.Length > 0 && Editor.SavedChanges);

    public LibraryPage()
    {
        InitializeComponent();
        ManagementPanes.Configure(Panes, NamesSplitter, EditorSplitter);
        FilterBar.ConfigureManagement(Search, Columns, dictionary: false);
        FilterBar.Changed += () => { if (!_syncing && !HasDraft) ShowColumns(); };
        Editor.ConfigureForSavedRules(allowUnset: true);
        Editor.DraftChanged += UpdateActions;
        List.DeleteRequested += DeleteSelection;
        SelectedFiles.RemoveFiles.Click += Delete;
    }

    internal void Populate(LayoutView[] items, string warning, bool loaded, Guid? select = null, int[]? savedIndices = null)
    {
        _all = items;
        _loaded = loaded;
        Warning.Text = warning;
        Warning.Visibility = warning.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        // When storage falls back, keep the draft readable but never redirect it to another folder.
        if (savedIndices == null && HasDraft)
        {
            _stale = true;
            UpdateActions();
            return;
        }
        _syncing = true;
        try
        {
            if (select != null && savedIndices == null) Find.Clear();
        }
        finally { _syncing = false; }
        ShowList(select ?? Selected?.Id, savedIndices);
        if (savedIndices != null) Columns.Focus();
    }

    private void FilterNames(object sender, TextChangedEventArgs e)
    {
        if (!_syncing && !HasDraft) ShowList(Selected?.Id);
    }

    private void ShowList(Guid? select, int[]? indices = null)
    {
        var visible = _all.Where(v => v.Name.Contains(Find.Text, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        _syncing = true;
        try
        {
            List.ItemsSource = visible;
            List.SelectOnly(visible.FirstOrDefault(v => v.Layout.Id == select) ?? visible.FirstOrDefault());
        }
        finally { _syncing = false; }
        Count.Text = $"{visible.Length:N0} / {_all.Length:N0} 件";
        NoNames.Text = _all.Length == 0 ? "登録なし" : "該当なし";
        NoNames.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Display(indices);
    }

    private void Choose(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (HasDraft && !ConfirmDiscard())
        {
            _syncing = true;
            try
            {
                List.SelectOnly(_current);
            }
            finally { _syncing = false; }
            return;
        }
        Display();
    }

    private void Display(int[]? indices = null)
    {
        var previous = Selected?.Id;
        var selected = List.SelectedItems.Cast<LayoutView>().ToArray();
        _current = selected.Length == 1 ? selected[0] : null;
        SelectedFiles.Display("レイアウト", selected.Select(v => v.Name).ToArray());
        FileDetails.Visibility = FileEditor.Visibility = EditorSplitter.Visibility =
            selected.Length > 1 ? Visibility.Collapsed : Visibility.Visible;
        var layout = Selected;
        Details.Visibility = layout == null ? Visibility.Collapsed : Visibility.Visible;
        Intro.Visibility = layout == null ? Visibility.Visible : Visibility.Collapsed;
        IntroTitle.Text = _all.Length == 0 ? "まだレイアウトがありません" : "レイアウトを選択してください";
        NameLabel.Text = layout?.Name ?? "";
        Summary.Text = layout == null ? "" :
            $"{layout.Columns.Length:N0} 列　保持 {layout.Columns.Count(c => c.Method == Method.Keep):N0}　" +
            $"未設定 {layout.Columns.Count(c => c.Method == Method.Unset):N0}　承認待ち {layout.Columns.Count(c => c.RequiresApproval == true):N0}";
        if (previous != layout?.Id)
        {
            FilterBar.ClearCandidates();
            FilterBar.Reset(notify: false);
        }
        ShowColumns(indices);
    }

    internal bool Shortcut(Key key, ModifierKeys modifiers) =>
        ManagementPanes.Shortcut(key, modifiers, Find, Search, Columns, FilterBar);

    private void ShowColumns(int[]? indices = null)
    {
        var rows = (Selected?.Columns ?? []).Where(c => FilterBar.Matches(c.Header, c.Method, c.RequiresApproval == true))
            .Select(c => new ColumnView(c)).ToArray();
        _syncing = true;
        try
        {
            Columns.ItemsSource = rows;
            var selected = indices?.ToHashSet();
            Columns.SelectRows(selected == null ? [] : rows.Where(r => selected.Contains(r.Column.Index)).ToArray());
        }
        finally { _syncing = false; }
        NoEntries.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        LoadRow();
    }

    private void SelectEntry(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (HasDraft && !ConfirmDiscard())
        {
            _syncing = true;
            try { Columns.SelectRows(_rows); }
            finally { _syncing = false; }
            return;
        }
        LoadRow();
    }

    private void LoadRow()
    {
        _rows = Columns.SelectedItems.Cast<ColumnView>().OrderBy(r => r.Column.Index).ToArray();
        EditForm.Visibility = _rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        EditHint.Visibility = _rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EditTitle.Text = _rows.Length > 1 ? "一括編集" : "項目を編集";
        Save.Content = _rows.Length > 1 ? $"{_rows.Length:N0} 列を保存" : "変更を保存";
        ColumnTitle.Text = _rows.Length switch
        {
            0 => "",
            1 => $"{_rows[0].Number}.  {_rows[0].Header}",
            _ => $"{_rows.Length:N0} 列を選択中　ヘッダー・列順は維持"
        };
        Editor.EditSavedRules(_rows.Select(r => r.Column.ToRule()).ToArray(), Session);
        FilterBar.ShowCount(FilteredCount, Columns.Items.Count, Selected?.Columns.Length ?? 0, _rows.Length);
        Scroll.ScrollToTop();
        UpdateActions();
    }

    private void UpdateActions()
    {
        bool dirty = HasDraft;
        List.IsEnabled = Columns.IsEnabled = !_stale;
        List.Editing = dirty;
        EditEntry.IsEnabled = _rows.Length != 0 && !_stale;
        FilterBar.IsEnabled = !dirty;
        Find.IsReadOnly = Search.IsReadOnly = dirty;
        ImportButton.IsEnabled = RefreshButton.IsEnabled = !dirty;
        CopyButton.IsEnabled = RenameButton.IsEnabled = ExportButton.IsEnabled = DeleteButton.IsEnabled =
            !dirty && Selected != null;
        UseButton.IsEnabled = !dirty && _loaded && Selected != null;
        UseButton.ToolTip = dirty ? "編集中の項目を保存または取り消してください。" :
            _loaded ? "選択したレイアウトを開いている CSV に適用します。" : "先に CSV を開いてください。";
        ChangedLabel.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
        Approval.Visibility = _rows.Any(r => r.Column.RequiresApproval == true) &&
            (!Editor.SavedEdit.ApplyMethod || Editor.CurrentRule.Method != Method.Unset)
            ? Visibility.Visible : Visibility.Collapsed;
        string? error = _stale ? "保存先が変わりました。入力内容を控え、取り消してからレイアウトを選び直してください。" :
            Editor.ValidationError;
        Save.IsEnabled = dirty && error == null;
        Save.ToolTip = error ?? (dirty ? "選択した列の設定をレイアウトに保存します（Ctrl+S）" : "変更はありません。");
        Message.Text = error ?? (Editor.CurrentRule.Method == Method.Keep ? "「保持」は元の値をそのまま出力します。" : "");
        Message.Visibility = Message.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal bool MayLeave()
    {
        if (!HasDraft) return true;
        if (!ConfirmDiscard()) return false;
        Revert();
        return true;
    }

    private void Revert()
    {
        if (_stale)
        {
            _stale = false;
            ShowList(null);
        }
        else LoadRow();
    }

    private void CancelEdit(object sender, RoutedEventArgs e)
    {
        Revert();
        Columns.Focus();
    }

    internal void RequestSave()
    {
        if (Selected != null && _rows.Length > 0 && Save.IsEnabled)
            SaveRequested?.Invoke(Selected, _rows.Select(r => r.Column.Index).ToArray(), Editor.SavedEdit);
    }

    private void Commit(object sender, RoutedEventArgs e) => RequestSave();

    private void FocusEntry(object sender, RoutedEventArgs e)
    {
        if (_rows.Length == 0) return;
        Scroll.ScrollToTop();
        Editor.Methods.Focus();
    }

    private void OpenEntry(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject target ||
            ItemsControl.ContainerFromElement(Columns, target) is not DataGridRow row || !row.IsSelected) return;
        e.Handled = true;
        FocusEntry(sender, e);
    }

    private void EntryKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.F2) || Keyboard.Modifiers != ModifierKeys.None || _rows.Length == 0) return;
        e.Handled = true;
        FocusEntry(sender, e);
    }

    private void EditorKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        CancelEdit(sender, e);
    }

    private void EntriesResized(object sender, ScrollChangedEventArgs e) =>
        ManagementPanes.FitRuleColumns(e, HeaderColumn, NumberColumn, MethodColumn, ParameterColumn, ReasonColumn);

    private void Use(object sender, RoutedEventArgs e) => ApplyRequested?.Invoke(Selected!);
    private void Copy(object sender, RoutedEventArgs e) => DuplicateRequested?.Invoke(Selected!);
    private void Rename(object sender, RoutedEventArgs e) => RenameRequested?.Invoke(Selected!);
    private void Export(object sender, RoutedEventArgs e) => ExportRequested?.Invoke(Selected!);
    private void Delete(object sender, RoutedEventArgs e) => DeleteSelection();

    private void DeleteSelection()
    {
        if (HasDraft || List.SelectedItems.Count == 0) return;
        DeleteRequested?.Invoke(List.SelectedItems.Cast<LayoutView>().Select(v => v.Layout).ToArray());
    }
    private void Import(object sender, RoutedEventArgs e) => ImportRequested?.Invoke();
    private void Refresh(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();
}
