using System.Windows;
using System.Windows.Controls;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.App;

public partial class MainWindow
{
    private const int PreviewPageSize = 128;

    private void FitWorkPage(object sender, SizeChangedEventArgs e)
    {
        // Limit the splitter without overwriting the user's preferred width on resize.
        Folders.MaxWidth = Math.Max(168, e.NewSize.Width - FolderSplitter.Width - 704);
    }

    private void FitDocument(object sender, SizeChangedEventArgs e)
    {
        // Reserve room for four filters and the sample selector in a narrow window.
        EditorColumn.Width = new GridLength(Math.Clamp(e.NewSize.Width - 464, 240, 276));
    }

    private void FitFilters(object sender, SizeChangedEventArgs e)
    {
        bool wrap = e.NewSize.Width < 745;
        Grid.SetRow(Filters, wrap ? 1 : 0);
        Grid.SetColumn(Filters, wrap ? 0 : 2);
        Grid.SetColumnSpan(Filters, wrap ? 4 : 1);
        Filters.HorizontalAlignment = HorizontalAlignment.Right;
        OnlyPending.Margin = new Thickness(wrap ? 0 : 8, 0, 0, 0);
        Filters.Margin = new Thickness(0, wrap ? 3 : 0, 0, 0);
        bool compact = e.NewSize.Width < 570;
        DirectLabel.Text = compact ? " 直接　" : " 直接識別子　";
        IndirectLabel.Text = compact ? " 間接　" : " 間接識別子　";
        SensitiveLabel.Text = compact ? " 機微　" : " 機微情報　";
        CautionLabel.Text = compact ? " 要注意　" : " 要注意情報　";
        OutputLabel.Text = compact ? "出力" : "出力文字コード";
    }

    private void RefreshActions()
    {
        Run.IsEnabled = _work.Ready && !Editor.HasDraft;
        SaveNew.IsEnabled = _work.Loaded && !Editor.HasDraft;
        Update.IsEnabled = SaveNew.IsEnabled && _work.Active != null;
        Update.ToolTip = _work.Active == null ? "一致する設定を適用してから更新できます。" :
            $"「{_work.Active.Name}」の設定を上書き";
        Unapply.IsEnabled = _work.Active != null || _work.Fields.Any(f => f.Setting.Origin != Origin.Manual ||
            f.Setting.Rule != Rule.Unset);
        Approve.Visibility = Show(_work.Candidates > 0);
        ApplyLayout.IsEnabled = Layouts.SelectedItem != null;
        LayoutHint.Visibility = Show(Layouts.SelectedItem == null);
        LayoutHint.Text = Layouts.IsEnabled ? "選択してください" : "保存なし";
        Welcome.Visibility = Show(!_work.Loaded);
        UpdateGroupActions();
        FirstSample.IsEnabled = PreviousSample.IsEnabled = _work.SampleNumber > 1;
        LastSample.IsEnabled = NextSample.IsEnabled = _work.SampleNumber < _work.SampleCount;
    }

    private void ChangeSample(object sender, RoutedEventArgs e)
    {
        int next = sender == FirstSample ? 1 : sender == LastSample ? _work.SampleCount :
            _work.SampleNumber + (sender == NextSample ? 1 : -1);
        _work.ShowSample(next);
        Editor.RefreshSample(_work.SampleNumber);
        RefreshActions();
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
        Editor.RefreshSample(_work.SampleNumber);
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

    private void UpdateReasons(string? reason)
    {
        var fields = Selection();
        if (fields.Length == 0) return;
        _work.UpdateReasons(fields, reason);
        BuildTable(fields[0].Number);
        FocusMethod();
        Status.Text = $"{fields.Length} 列の理由を更新しました。処理方法と承認状態は変更していません。";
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
        _work.Assign(fields, rule, preserveReasons: rule.Method != Method.Unset && !Editor.ReasonEdited);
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
        if (!Confirm($"レイアウトから流用した承認待ちの全 {candidates.Length} 列を承認しますか？\n絞り込みで非表示の列も対象です。" + warning,
                "流用した列設定を一括承認")) return;
        _work.Approve();
        BuildTable();
        Status.Text = "流用した列設定を承認しました。新規・重複の列があれば手動で設定してください。";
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
