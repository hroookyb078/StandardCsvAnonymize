using System.Windows;
using System.Windows.Controls;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.App;

public partial class MainWindow
{
    private void FitWorkPage(object sender, SizeChangedEventArgs e)
    {
        // Limit the splitter without overwriting the user's preferred width on resize.
        Folders.MaxWidth = Math.Max(168, e.NewSize.Width - FolderSplitter.Width - 704);
    }

    private void FitFileBar(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        double width = e.NewSize.Width;
        bool narrow = width < 440;
        InputLabel.Visibility = Show(!narrow);
        // Leave room for the full CP932 (Shift_JIS) caption next to the drop-down arrow.
        InputCode.Width = narrow ? 134 : width < 540 ? 144 : 156;
        InputCode.FontSize = narrow ? 12 : width < 540 ? 13 : FontSize;
        OpenAnother.Padding = new Thickness(narrow ? 3 : 8, 5, narrow ? 3 : 8, 5);
        OpenAnother.Margin = new Thickness(0, 0, narrow ? 4 : 8, 0);
        ReloadFile.Padding = new Thickness(narrow ? 4 : 8, 5, narrow ? 4 : 8, 5);
        ReloadFile.FontSize = narrow ? 13 : FontSize;
        CloseLabel.Visibility = Show(width >= 540);
        CloseIcon.Visibility = Show(width < 540);
    }

    private void FitDictionaryBar(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        // Keep all dictionary actions in one row, including beside the folder pane.
        double width = e.NewSize.Width;
        bool narrow = width < 436;
        Groups.FontSize = width < 400 ? 12 : narrow ? 13 : FontSize;
        DictionaryLabel.Visibility = Show(width >= 400);
        DictionaryLabel.Text = width < 525 ? "辞書" : "マスキング辞書";
        TextBlock.SetFontSize(DictionaryActions, narrow ? 13 : FontSize);
        ApplyGroup.Padding = new Thickness(narrow ? 4 : 8, 5, narrow ? 4 : 8, 5);
        SaveGroup.Padding = new Thickness(narrow ? 4 : 8, 4, narrow ? 4 : 8, 4);
    }

    private void FitDocument(object sender, SizeChangedEventArgs e)
    {
        // Reserve room for four filters and the sample selector in a narrow window.
        EditorColumn.Width = new GridLength(Math.Clamp(e.NewSize.Width - 464, 240, 276));
    }

    private void FitFilters(object sender, SizeChangedEventArgs e)
    {
        bool wrap = e.NewSize.Width < 800;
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
        RefreshSampleButtons();
    }

    private void ResetFields()
    {
        ResetSampleNavigation();
        _changing = true;
        Search.Clear();
        OnlyPending.IsChecked = OnlyPersonal.IsChecked = OnlyMasked.IsChecked = OnlyKept.IsChecked = false;
        FieldsTab.IsChecked = true;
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
        var filter = new ColumnFilter(OnlyPending.IsChecked == true, OnlyPersonal.IsChecked == true,
            OnlyMasked.IsChecked == true, OnlyKept.IsChecked == true);
        var filtered = _work.Fields.Where(f => filter.Matches(f) &&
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
}
