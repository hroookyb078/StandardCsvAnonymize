using System.Windows;
using System.Windows.Controls;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.App;

public partial class MainWindow
{
    private const int PreviewPageSize = 128;

    private void RefreshActions()
    {
        bool ready = _work.Ready && !Editor.HasDraft;
        SaveNew.IsEnabled = Run.IsEnabled = ready;
        Update.IsEnabled = ready && _work.Active != null;
        Update.ToolTip = _work.Active == null ? "一致する設定を適用してから更新できます。" :
            $"「{_work.Active.Name}」の設定を上書き";
        Unapply.IsEnabled = _work.Active != null || _work.Fields.Any(f => f.Setting.Origin != Origin.Manual ||
            f.Setting.Rule.Method != Method.Unset);
        Approve.Visibility = Show(_work.Candidates > 0);
        ApplyLayout.IsEnabled = Layouts.SelectedItem != null;
        LayoutHint.Visibility = Show(Layouts.SelectedItem == null);
        LayoutHint.Text = Layouts.IsEnabled ? "レイアウトを選択" : "保存済みレイアウトなし";
        Welcome.Visibility = Show(!_work.Loaded);
    }

    private void ResetFields()
    {
        _changing = true;
        Search.Clear();
        OnlyPending.IsChecked = OnlyPersonal.IsChecked = OnlyMasked.IsChecked = OnlyKept.IsChecked = false;
        FieldsTab.IsChecked = true;
        int count = _work.Fields.Length;
        PreviewRange.ItemsSource = Enumerable.Range(0, (count + PreviewPageSize - 1) / PreviewPageSize)
            .Select(i => $"{i * PreviewPageSize + 1} ～ {Math.Min((i + 1) * PreviewPageSize, count)} 列目").ToArray();
        PreviewRange.SelectedIndex = count == 0 ? -1 : 0;
        PreviewRange.Visibility = Show(count > PreviewPageSize);
        _changing = false;
        BuildTable();
        ShowPreview();
    }

    private void Filter(object sender, RoutedEventArgs e)
    {
        if (!_started || _changing) return;
        BuildTable();
    }

    private void BuildTable(int? selectNumber = null)
    {
        _changing = true;
        bool pending = OnlyPending.IsChecked == true, masked = OnlyMasked.IsChecked == true, kept = OnlyKept.IsChecked == true;
        var filtered = _work.Fields.Where(f =>
            (OnlyPersonal.IsChecked != true || f.Personal) &&
            ((!pending && !masked && !kept) || (pending && f.Pending) || (masked && f.Masked) || (kept && f.Keep)) &&
            f.Setting.Header.Contains(Search.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
        Fields.ItemsSource = filtered;
        var selected = filtered.FirstOrDefault(f => f.Number >= (selectNumber ?? 1)) ?? filtered.LastOrDefault();
        Fields.SelectedItem = selected;
        if (selected != null)
        {
            Fields.CurrentCell = new DataGridCellInfo(selected, MethodColumn);
            Fields.ScrollIntoView(selected, MethodColumn);
        }
        NoMatches.Visibility = Show(selected == null);
        _changing = false;
        FieldSelected(null, null);
    }

    private FieldView[] Selection() => Fields.SelectedItems.Cast<FieldView>().OrderBy(x => x.Number).ToArray();

    private void FieldSelected(object? sender, SelectionChangedEventArgs? e)
    {
        if (_changing || !_started) return;
        if (Editor.HasDraft) Status.Text = "選択を変更したため、反映前の入力は破棄されました。";
        Editor.SelectFields(Selection());
        RefreshActions();
    }

    private void Commit(Rule rule)
    {
        var fields = Selection();
        if (fields.Length == 0) return;
        if (rule.Method == Method.HmacSha256 && Editor.KeyChanged)
        {
            if (!Confirm("秘密鍵を変更すると、設定済みの HMAC 列と、これから開く CSV のすべてに新しい鍵が適用されます。\n" +
                "変更前の鍵で出力した値とは一致しなくなります。秘密鍵を変更しますか？", "共通の秘密鍵を変更")) return;
            _work.Key.Restore(Editor.Secret.Text);
        }
        if (rule.Method == Method.Keep && (fields.Length > 1 || fields[0].Candidate) &&
            !Confirm($"選択した {fields.Length:N0} 列は元の値がそのまま出力されます。保持しますか？")) return;
        _work.Assign(fields, rule);
        BuildTable(fields[0].Number);
        FocusMethod();
        Status.Text = rule.Method == Method.Unset ? $"{fields.Length} 列の設定を解除しました。" :
            $"{fields.Length} 列に「{rule.Method.Caption()}」を反映しました。";
    }

    private void ApproveCandidates(object sender, RoutedEventArgs e)
    {
        var candidates = _work.Fields.Where(f => f.Candidate).ToArray();
        var keeps = candidates.Where(f => f.Keep).ToArray();
        string warning = keeps.Length == 0 ? "" :
            $"\n\nこのうち {keeps.Length} 列は「保持」です。元の値がそのまま出力されます。\n" +
            string.Join("、", keeps.Take(12).Select(f => $"{f.Number} 列目")) + (keeps.Length > 12 ? " ほか" : "");
        if (Editor.HasDraft) { Warn("編集中の設定を先に反映してください。"); return; }
        if (!Confirm($"絞り込み対象外を含む全 {candidates.Length} 列の候補を承認しますか？" + warning,
                "テンプレートの候補を承認")) return;
        _work.Approve();
        BuildTable();
        Status.Text = "候補を承認しました。新規・重複の列があれば手動で設定してください。";
    }

    private void SwitchPreview(object sender, RoutedEventArgs e)
    {
        if (_started && !_changing) ShowPreview();
    }

    private void RangeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_started && !_changing) ShowPreview();
    }

    public sealed class SampleRow(int number, string[] values, FieldView[] fields, bool masked)
    {
        public int Number => number;
        public string this[int index] => masked ? fields[index].Transform(values[index]) : Labels.Cell(values[index]);
    }
}
