using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.App;

public partial class OptionsPage : UserControl
{
    internal static readonly Choice<CsvEncoding>[] Inputs = [new(CsvEncoding.Auto, "自動判定"),
        new(CsvEncoding.Utf8, "UTF-8"), new(CsvEncoding.Cp932, CsvEncoding.Cp932.Caption())];
    internal static readonly Choice<CsvEncoding>[] Outputs = [new(CsvEncoding.Auto, "入力と同じ"),
        new(CsvEncoding.Utf8, "UTF-8 (BOM なし)"), new(CsvEncoding.Utf8Bom, "UTF-8 (BOM)"),
        new(CsvEncoding.Cp932, CsvEncoding.Cp932.Caption())];
    internal static readonly Choice<LineEnding>[] Endings = [new(LineEnding.Auto, "入力と同じ"),
        new(LineEnding.CrLf, "CRLF"), new(LineEnding.Lf, "LF"), new(LineEnding.Cr, "CR")];

    private SettingsProfile _profile = null!;
    private PersonalTerm[] _items = [];
    internal IDialogs Dialogs { private get; set; } = null!;
    internal Func<string, bool> Confirm { get; set; } = null!;
    public event Action<Preferences>? SaveRequested;
    public event Action<Preferences, string>? DistributeRequested;
    public event Action? ImportRequested;
    public event Action<PersonalTerm[]>? ExportRequested;

    internal sealed record TermView(int Number, PersonalTerm Item)
    {
        public string Name => Item.Name;
        public string Category => $"{Item.Category.Symbol()}  {Item.Category.Caption()}";
        public string Match => Item.Match.Caption();
    }

    public OptionsPage()
    {
        InitializeComponent();
        VersionText.Text = $"ふつうのCSVマスキング　{typeof(App).Assembly.GetName().Version?.ToString(3)}　　加工結果の匿名性は保証されません。出力内容を必ず確認してください。";
        Input.ItemsSource = Inputs;
        Output.ItemsSource = Outputs;
        Ending.ItemsSource = Endings;
        Category.ItemsSource = Enum.GetValues<PersonalCategory>().Select(x => new Choice<PersonalCategory>(x, x.Caption()));
        Match.ItemsSource = Enum.GetValues<MatchMode>().Select(x => new Choice<MatchMode>(x, x.Caption()));
    }

    internal void ShowProfile(SettingsProfile profile, bool temporary)
    {
        _profile = profile;
        Mode.Text = (profile.Portable ? "EXE と同じフォルダーの設定" : "ユーザーごとの設定") +
            (temporary ? "　｜　既定フォルダーに一時切替中" : "");
        Location.Text = $"設定の保存先　{profile.ConfigPath}\n個人情報の項目　{profile.TermsPath}";
    }

    internal void ShowFallback(Preferences settings, SettingsProfile profile)
    {
        ShowProfile(profile, true);
        Folder.Text = settings.LayoutFolder;
        AutoApply.IsChecked = settings.AutoApply;
    }

    private int _sampleSize = Preferences.Default.SampleSize;

    public void ShowOptions(Preferences settings, SettingsProfile profile, bool temporary = false)
    {
        ShowProfile(profile, temporary);
        Input.SelectedValue = settings.InputEncoding;
        Output.SelectedValue = settings.OutputEncoding;
        Ending.SelectedValue = settings.OutputEnding;
        Folder.Text = settings.LayoutFolder;
        _sampleSize = settings.SampleSize;
        SampleNote.Text = $"項目設定でも最終レコードまで移動できます。短縮 HMAC の重複確認には先頭から最大 {_sampleSize} 行のサンプルを使います。";
        AutoApply.IsChecked = settings.AutoApply;
        ShowNames(settings.PersonalItems ?? PersonalNames.Defaults);
    }

    internal void ShowNames(PersonalTerm[] names, int index = -1)
    {
        _items = names;
        foreach (var column in Names.Columns) column.SortDirection = null;
        Names.ItemsSource = names.Select((item, i) => new TermView(i + 1, item)).ToArray();
        NameCount.Text = $"{names.Length} 件";
        Names.SelectedIndex = index;
        if (index >= 0) Names.ScrollIntoView(Names.SelectedItem);
        FillEditor();
    }

    private void NameSelected(object sender, SelectionChangedEventArgs e) => FillEditor();

    private void FillEditor()
    {
        int i = Names.SelectedIndex;
        var item = (Names.SelectedItem as TermView)?.Item;
        EditTitle.Text = item == null ? "新しい項目" : $"No. {i + 1} を編集";
        NameInput.Text = item?.Name ?? "";
        Category.SelectedValue = item?.Category ?? PersonalCategory.Direct;
        Match.SelectedValue = item?.Match ?? MatchMode.Partial;
        EditName.IsEnabled = RemoveName.IsEnabled = item != null;
        MoveUp.IsEnabled = i > 0;
        MoveDown.IsEnabled = i >= 0 && i < _items.Length - 1;
        NameError.Text = "";
    }

    private void NewName(object sender, RoutedEventArgs e)
    {
        Names.SelectedIndex = -1;
        FillEditor();
        NameInput.Focus();
    }

    private PersonalTerm InputTerm => new(NameInput.Text.Trim(), (PersonalCategory)Category.SelectedValue,
        (MatchMode)Match.SelectedValue);

    private bool HasInput => (Names.SelectedItem as TermView)?.Item is { } selected
        ? InputTerm != selected : NameInput.Text.Trim() != "";

    internal bool IsChanged(Preferences saved) => HasInput ||
        (Collect() with { PersonalItems = null }) != (saved with { PersonalItems = null }) ||
        !_items.SequenceEqual(saved.PersonalItems ?? PersonalNames.Defaults);

    private bool ReadyToSave()
    {
        if (!HasInput) return true;
        PersonalTab.IsSelected = true;
        NameError.Text = "入力した内容を先に「登録」または「修正」してください。";
        NameInput.Focus();
        return false;
    }

    private void ChangeName(object sender, RoutedEventArgs e)
    {
        var items = _items.ToList();
        int index = Names.SelectedIndex;
        if (sender == AddName) { items.Add(InputTerm); index = items.Count - 1; }
        else if (index < 0) return;
        else if (sender == EditName) items[index] = InputTerm;
        else
        {
            if (!Confirm("選択した項目を一覧から削除しますか？")) return;
            items.RemoveAt(index);
            index = Math.Min(index, items.Count - 1);
        }
        try { _ = new PersonalNames(items); }
        catch (UserError error) { NameError.Text = error.Message; return; }
        ShowNames(items.ToArray(), index);
    }

    private void MoveName(object sender, RoutedEventArgs e)
    {
        int index = Names.SelectedIndex;
        int next = index + (sender == MoveUp ? -1 : 1);
        if (index < 0 || next < 0 || next >= _items.Length || !ReadyToSave()) return;
        var copy = _items.ToArray();
        (copy[index], copy[next]) = (copy[next], copy[index]);
        ShowNames(copy, next);
    }

    private void SortNames(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (ReadyToSave()) SortBy(e.Column);
    }

    internal void SortBy(DataGridColumn column)
    {
        bool ascending = column.SortDirection != ListSortDirection.Ascending;
        var selected = (Names.SelectedItem as TermView)?.Item;
        Func<PersonalTerm, object> key = column.SortMemberPath switch
        {
            "Category" => t => t.Category,
            "Match" => t => t.Match,
            _ => t => t.Name
        };
        var sorted = (ascending ? _items.OrderBy(key) : _items.OrderByDescending(key)).ToArray();
        ShowNames(sorted, Array.IndexOf(sorted, selected));
        column.SortDirection = ascending ? ListSortDirection.Ascending : ListSortDirection.Descending;
    }

    private void RestoreNames(object sender, RoutedEventArgs e)
    {
        if (Confirm("現在の一覧を基本セットに置き換えますか？")) ShowNames(PersonalNames.Defaults);
    }

    private void Reset(object sender, RoutedEventArgs e)
    {
        if (Confirm("個人情報の項目も含め、すべての設定を既定値に戻しますか？"))
            ShowOptions(_profile.Defaults, _profile);
    }

    private void Import(object sender, RoutedEventArgs e) => ImportRequested?.Invoke();

    private void Export(object sender, RoutedEventArgs e)
    {
        if (ReadyToSave()) ExportRequested?.Invoke(_items);
    }

    private void Distribute(object sender, RoutedEventArgs e)
    {
        if (!ReadyToSave()) return;
        if (Dialogs.ChooseFolder("配布用設定を書き出すフォルダーを選択") is { } path)
            DistributeRequested?.Invoke(Collect(), path);
    }

    internal static string Notices()
    {
        var assembly = typeof(OptionsPage).Assembly;
        return "市区町村名データ\n出典：デジタル庁「アドレス・ベース・レジストリ 市区町村マスター」\n" +
            "https://data.address-br.digital.go.jp/mt_city/mt_city_all.csv.zip\n" +
            "本アプリの開発者が都道府県・郡・市区町村名を抽出し、照合用に加工しました。\n" +
            "https://www.digital.go.jp/policies/base_registry_address_tos\n\n" +
            string.Join("\n\n", new[] { "App.license", "Runtime.license", "Desktop.license", "Runtime.notices" }.Select(resource =>
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            return resource + "\n\n" + reader.ReadToEnd();
        }));
    }

    private void ShowNotices(object sender, RoutedEventArgs e)
    {
        var dialog = new Window
        {
            Owner = Window.GetWindow(this), Title = "ライセンス", Width = 760, Height = 490,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new TextBox { Text = Notices(), IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(14) }
        };
        dialog.ShowDialog();
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        if (Dialogs.ChooseFolder("レイアウトと辞書の保存先を選択") is { } path) Folder.Text = path;
    }

    private Preferences Collect() =>
        new(1, _sampleSize, (CsvEncoding)Input.SelectedValue,
            (CsvEncoding)Output.SelectedValue, (LineEnding)Ending.SelectedValue,
            Folder.Text, AutoApply.IsChecked == true, _items);

    private void Save(object sender, RoutedEventArgs e)
    {
        if (ReadyToSave()) SaveRequested?.Invoke(Collect());
    }
}
