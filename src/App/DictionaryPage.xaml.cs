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
    private bool _syncing;
    private bool _selecting;
    private bool _customWidths;
    internal SessionKey Session { private get; set; } = null!;
    internal Func<bool> ConfirmDiscard { private get; set; } = null!;
    internal bool HasDraft => EntryEditor.HasDraft;

    internal event Action<string>? SelectionRequested;
    internal GroupEntry? SelectedEntry => (Entries.SelectedItem as EntryView)?.Entry;

    public DictionaryPage()
    {
        InitializeComponent();
        AddEntry.Click += (_, _) => StartAdding();
        EditEntry.Click += (_, _) => FocusEntry();
        EntryEditor.Canceled += RevertEntry;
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
            if (group == null && List.SelectedItem != null) List.SelectedItem = null;
            return;
        }
        _current = group;
        if (!HasDraft) EntryEditor.End();
        if (group != null && !List.Items.Contains(group.Name) && Find.Text.Length > 0) Find.Clear();
        else SyncSelection();
        NameLabel.Text = group?.Name ?? "";
        Summary.Text = group == null ? "" :
            $"{group.Entries.Length:N0} 項目　保持 {group.Entries.Count(e => e.Method == Method.Keep):N0} 項目　" +
            $"最終更新 {group.SavedAt.ToLocalTime():yyyy/MM/dd HH:mm}";
        if (Search.Text.Length != 0) Search.Clear();
        else ShowEntries();
    }

    internal void SelectSaved(MaskingGroup group, GroupEntry entry)
    {
        EntryEditor.End();
        string filter = Search.Text;
        Display(group);
        if (entry.Header.Contains(filter, StringComparison.OrdinalIgnoreCase)) Search.Text = filter;
        var row = Entries.Items.Cast<EntryView>().FirstOrDefault(e => e.Entry == entry);
        if (row == null) return;
        Entries.SelectedItem = row;
        Entries.ScrollIntoView(row);
        Entries.Focus();
    }

    private void FilterNames(object sender, TextChangedEventArgs e) => ShowNames();

    private void ShowNames()
    {
        var names = _names.Where(n => n.Contains(Find.Text, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        List.ItemsSource = names;
        Count.Text = $"{names.Length:N0} / {_names.Length:N0} 件の辞書";
        NoNames.Text = _names.Length == 0 ? "まだ辞書がありません" : "該当する辞書がありません";
        NoNames.Visibility = names.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SyncSelection();
    }

    internal void SyncSelection()
    {
        _syncing = true;
        try
        {
            List.SelectedItem = _current != null && List.Items.Contains(_current.Name) ? _current.Name : null;
            if (List.SelectedItem != null) List.ScrollIntoView(List.SelectedItem);
        }
        finally { _syncing = false; }
        // Filtering does not switch the active dictionary. Hide actions on a filtered-out selection.
        Details.Visibility = List.SelectedItem == null ? Visibility.Collapsed : Visibility.Visible;
        Intro.Visibility = List.SelectedItem == null ? Visibility.Visible : Visibility.Collapsed;
        if (List.SelectedItem == null && !HasDraft)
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
        if (!_syncing && List.SelectedItem is string name) SelectionRequested?.Invoke(name);
    }

    private void FilterEntries(object sender, TextChangedEventArgs e) => ShowEntries();

    private void ShowEntries()
    {
        var all = _current?.Entries ?? [];
        _selecting = true;
        try
        {
            Entries.SelectedItem = null;
            Entries.ItemsSource = all.Where(e => e.Header.Contains(Search.Text, StringComparison.OrdinalIgnoreCase))
                .Select(e => new EntryView(e)).ToArray();
        }
        finally { _selecting = false; }
        if (!HasDraft) EntryEditor.End();
        NoEntries.Visibility = Entries.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoEntries.Text = all.Length == 0
            ? "「項目を追加」でヘッダーの条件と処理方法を登録できます。"
            : "該当するヘッダーがありません。";
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        bool selected = SelectedEntry != null;
        EditEntry.IsEnabled = selected;
        RemoveEntry.IsEnabled = selected && !HasDraft;
        bool editing = EntryEditor.Group != null;
        EditHint.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        EditPrompt.Text = List.SelectedItem == null ? "左の一覧から辞書を選んでください。" :
            "中央の項目を選択すると、ここで条件や処理を編集できます。「項目を追加」で新しく登録できます。";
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
        if (_current != null && SelectedEntry is { } selected)
            EntryEditor.Start(_current, selected, Session);
        else EntryEditor.End();
        Entries.Focus();
    }

    private void ClearRow()
    {
        _selecting = true;
        try { Entries.SelectedItem = null; }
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
        if (_current == null || SelectedEntry is not { } selected) return;
        if (EntryEditor.Original != selected) EntryEditor.Start(_current, selected, Session);
        EntryEditor.FocusHeader();
    }

    private void SelectEntry(object sender, SelectionChangedEventArgs e)
    {
        if (_selecting || _current == null) return;
        if (HasDraft && !ConfirmDiscard())
        {
            _selecting = true;
            try
            {
                Entries.SelectedItem = Entries.Items.Cast<EntryView>().FirstOrDefault(v => v.Entry == EntryEditor.Original);
                if (Entries.SelectedItem != null) Entries.ScrollIntoView(Entries.SelectedItem);
            }
            finally { _selecting = false; }
            return;
        }
        RevertEntry();
    }

    private void OpenEntry(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject target ||
            ItemsControl.ContainerFromElement(Entries, target) is not DataGridRow row || row.Item != Entries.SelectedItem) return;
        e.Handled = true;
        FocusEntry();
    }

    private void EntryKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.F2) || Keyboard.Modifiers != ModifierKeys.None || SelectedEntry == null) return;
        e.Handled = true;
        FocusEntry();
    }

    private void EntriesResized(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportWidthChange == 0 || e.ViewportWidth <= 0) return;
        // At narrow widths the reason remains available in the editor. Divide
        // the freed space using the viewport, which excludes the scrollbar.
        if (e.ViewportWidth < 540)
        {
            ReasonColumn.Visibility = Visibility.Collapsed;
            double available = e.ViewportWidth - MatchColumn.ActualWidth - MethodColumn.ActualWidth;
            double header = Math.Max(HeaderColumn.MinWidth, Math.Floor(available / 2.4));
            HeaderColumn.Width = new DataGridLength(header);
            ParameterColumn.Width = new DataGridLength(Math.Max(ParameterColumn.MinWidth, available - header));
        }
        else if (ReasonColumn.Visibility == Visibility.Collapsed)
        {
            ReasonColumn.Visibility = Visibility.Visible;
            HeaderColumn.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
            ParameterColumn.Width = new DataGridLength(1.4, DataGridLengthUnitType.Star);
        }
    }

    private void PanesResized(object sender, SizeChangedEventArgs e)
    {
        if (!_customWidths && e.WidthChanged) DefaultWidths();
    }

    private void DefaultWidths()
    {
        double width = Panes.ActualWidth - NamesSplitter.ActualWidth - EditorSplitter.ActualWidth;
        if (width <= 0) return;
        double names = Math.Clamp(width * 0.16, 140, 164);
        double editor = Math.Clamp(width * 0.30, 284, 390);
        NamesColumn.Width = new GridLength(names, GridUnitType.Star);
        RulesColumn.Width = new GridLength(Math.Max(1, width - names - editor), GridUnitType.Star);
        EditorColumn.Width = new GridLength(editor, GridUnitType.Star);
    }

    private void StartResize(object sender, RoutedEventArgs e) => _customWidths = true;

    private void ResizeKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right) _customWidths = true;
    }

    private void ResetWidths(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        _customWidths = false;
        DefaultWidths();
        e.Handled = true;
    }
}
