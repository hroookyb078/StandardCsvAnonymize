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
        public bool HasReason => !string.IsNullOrWhiteSpace(Rule.Reason);
        public bool HasDetails => Rule.Method is not (Core.Method.Blank or Core.Method.Keep or Core.Method.Unset);
    }

    private readonly bool _needsSelection;
    internal RuleChoice? Selection { get; private set; }

    public GroupReviewWindow(MaskingGroup group, string[] headers)
    {
        InitializeComponent();
        Title = "辞書適用";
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
        Message.Text = $"競合 {conflict.Position:N0} / {conflict.Total:N0}　処理方法と理由を確認し、使う設定を選んでください。";
        Choices.ItemsSource = conflict.Options.Select(o => new Summary(o.Source, o.Rule, true)).ToArray();
        Accept.IsEnabled = false;
        Batch.Visibility = Visibility.Visible;
        AllBefore.IsEnabled = conflict.HasPrevious;
        AllAfter.IsEnabled = conflict.HasSingleChange;
        if (!conflict.HasPrevious)
            AllBefore.ToolTip = AllAfter.ToolTip = "新規の同名列には変更前の設定がありません。個別に選んでください。";
        else if (!conflict.HasSingleChange)
            AllAfter.ToolTip = "変更後の候補が複数あります。使用する設定を個別に選んでください。";
        Warning.Text = (!conflict.HasPrevious ? "新規の同名列です。使用する列を個別に選んでください。" :
            !conflict.HasSingleChange ? "変更後の候補が複数あるため、変更後を使う場合は個別に選んでください。" :
            "一括選択は選択済みを含む今回の全競合に適用します。変更後の候補が複数ある場合は個別に選びます。") +
            " キャンセルで今回の操作全体を取り消します。";
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (_needsSelection) Accept.IsEnabled = Choices.SelectedIndex >= 0;
    }

    private void ChooseAll(object sender, RoutedEventArgs e)
    {
        if (!_needsSelection || sender is not Button { IsEnabled: true }) return;
        Selection = new RuleChoice(sender == AllBefore ? 0 : 1, ApplyToAll: true);
        DialogResult = true;
    }

    private void Confirm(object sender, RoutedEventArgs e)
    {
        if (_needsSelection)
        {
            if (Choices.SelectedIndex < 0) return;
            Selection = new RuleChoice(Choices.SelectedIndex);
        }
        DialogResult = true;
    }
}
