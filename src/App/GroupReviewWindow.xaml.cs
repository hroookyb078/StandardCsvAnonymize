using System.Windows;
using System.Windows.Controls;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.App;

public partial class GroupReviewWindow : Window
{
    private sealed record Summary(string Label, Rule Rule, bool RequiresChoice = false)
    {
        public string Method => Rule.Method.Caption();
        public string Details => Rule.Describe();
        public bool HasDetails => Rule.Method is not (Core.Method.Blank or Core.Method.Keep or Core.Method.Unset);
    }

    private readonly bool _needsSelection;

    public GroupReviewWindow(MaskingGroup group, string[] headers)
    {
        InitializeComponent();
        Title = "グループを適用";
        Heading.Text = $"「{group.Name}」を適用しますか？";
        var match = group.Match(headers);
        Message.Text = $"全 {headers.Length:N0} 列のうち {match.Columns:N0} 列が一致します。うち {match.Kept:N0} 列は「保持」です。" +
            (match.Duplicates > 0 ? $" 重複する {match.Duplicates:N0} 列は個別に確認します。" : "");
        var map = group.Entries.ToDictionary(e => e.Header, StringComparer.Ordinal);
        Choices.ItemsSource = headers.Select((h, i) => (Header: h, Column: i + 1))
            .Where(item => map.ContainsKey(item.Header))
            .Select(item => new Summary($"{item.Column}　{Labels.Cell(item.Header)}", map[item.Header].ToRule())).ToArray();
        Warning.Text = "「保持」は元の値をそのまま出力します。異なる設定と重複項目は、続けて適用内容を選択します。";
        Accept.Content = "適用する";
        Decline.Content = "適用しない";
    }

    public GroupReviewWindow(GroupConflict conflict)
    {
        _needsSelection = true;
        InitializeComponent();
        Title = "同じヘッダーの設定を選択";
        Heading.Text = Labels.Cell(conflict.Header);
        Message.Text = "同じ名前の項目に複数の設定候補があります。使う設定を1つ選んでください。";
        Choices.ItemsSource = conflict.Options.Select(o => new Summary(o.Source, o.Rule, true)).ToArray();
        Accept.IsEnabled = false;
        Warning.Text = "キャンセルすると、今回の操作全体を取り消します。「保持」を選ぶ場合は内容をご確認ください。";
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (_needsSelection) Accept.IsEnabled = Choices.SelectedIndex >= 0;
    }

    private void Confirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
