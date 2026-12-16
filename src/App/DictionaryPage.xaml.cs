using System.Windows;
using System.Windows.Controls;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.App;

public partial class DictionaryPage : UserControl
{
    private sealed record EntryView(GroupEntry Entry)
    {
        public string Header => Labels.Cell(Entry.Header);
        public string MethodName => Entry.Method.Caption();
        public string Parameter => Entry.ToRule().Describe();
        public string Reason => Labels.Cell(Entry.Reason);
    }

    private string[] _names = [];
    private MaskingGroup? _current;
    private bool _syncing;

    internal event Action<string>? SelectionRequested;
    internal GroupEntry? SelectedEntry => (Entries.SelectedItem as EntryView)?.Entry;

    public DictionaryPage()
    {
        InitializeComponent();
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
        if (group != null && !List.Items.Contains(group.Name) && Find.Text.Length > 0) Find.Clear();
        else SyncSelection();
        NameLabel.Text = group?.Name ?? "";
        Summary.Text = group == null ? "" :
            $"{group.Entries.Length:N0} 項目　保持 {group.Entries.Count(e => e.Method == Method.Keep):N0} 項目　" +
            $"最終更新 {group.SavedAt.ToLocalTime():yyyy/MM/dd HH:mm}";
        if (Search.Text.Length != 0) Search.Clear();
        else ShowEntries();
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

    private void SyncSelection()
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
        Entries.ItemsSource = all.Where(e => e.Header.Contains(Search.Text, StringComparison.OrdinalIgnoreCase))
            .Select(e => new EntryView(e)).ToArray();
        NoEntries.Visibility = Entries.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoEntries.Text = all.Length == 0
            ? "まだ項目がありません。CSV 処理で列の設定を確定し、「辞書更新」を押してください。"
            : "該当するヘッダーがありません。";
        RemoveEntry.IsEnabled = SelectedEntry != null;
    }

    private void SelectEntry(object sender, SelectionChangedEventArgs e) => RemoveEntry.IsEnabled = SelectedEntry != null;
}
