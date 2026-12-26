using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using StandardCsvAnonymize.App;

internal static partial class Program
{
    private static void CheckWorkspaceLayout(MainWindow w)
    {
        double Left(FrameworkElement view) => view.TranslatePoint(new Point(0, 0), w.Shell).X;
        double Gap(FrameworkElement left, FrameworkElement right) => Left(right) - Left(left) - left.ActualWidth;

        void CheckRow(params FrameworkElement[] items)
        {
            foreach (var view in items)
                Check(view.IsVisible && view.ActualWidth > 0 && Left(view) >= 0 &&
                    Left(view) + view.ActualWidth <= w.Shell.ActualWidth + 1, "Offscreen control: " + view.Name);
            for (int i = 1; i < items.Length; i++)
            {
                var prev = items[i - 1];
                var next = items[i];
                Check(Gap(prev, next) >= -1 && Math.Abs(prev.TranslatePoint(new Point(0, prev.ActualHeight / 2), next).Y
                    - next.ActualHeight / 2) < 3, "Order or alignment: " + prev.Name + " and " + next.Name);
            }
        }

        CheckRow(w.WorkTab, w.LibraryTab, w.DictionaryTab, w.SettingsTab, w.HelpButton);
        CheckRow(w.OpenAnother, w.InputCode, w.ReloadFile, w.CloseFile, w.DictionaryIcon, w.Groups,
            w.ReloadGroups, w.ApplyGroup, w.SaveGroup, w.SaveGroupOptions);
        Check(Gap(w.FileBar, w.DictionaryBar) >= 6 && w.FileBar.IsAncestorOf(w.CloseFile) &&
            w.DictionaryBar.IsAncestorOf(w.Groups) && w.DictionaryBar.IsAncestorOf(w.SaveGroupOptions) &&
            !w.DictionaryHint.IsVisible && w.ReloadGroups.TranslatePoint(new Point(), w.WorkTab).Y >= w.WorkTab.ActualHeight,
            "Keep navigation, file actions and the dictionary distinct");
        Check(Gap(w.Groups, w.ReloadGroups) <= 6 && Gap(w.ReloadGroups, w.ApplyGroup) <= 8 &&
            Gap(w.ApplyGroup, w.SaveGroup) <= 9 && Gap(w.SaveGroup, w.SaveGroupOptions) <= 2,
            "Keep the picker, reload, apply and update actions together in reading order");
        Check(w.Groups.ActualWidth >= 88 && w.FileTitle.ActualWidth >= 68 && w.WorkspaceTools.ActualHeight <= 48 &&
            w.SaveGroupOptions.IsEnabled == w.SaveGroup.IsEnabled,
            $"Single toolbar row, file {w.FileTitle.ActualWidth}, dictionary {w.Groups.ActualWidth}, height {w.WorkspaceTools.ActualHeight}");
        CheckRow(w.FieldsTab, w.OriginalTab, w.MaskedTab, w.CompareTab, w.LayoutLabel, w.Layouts, w.ApplyLayout,
            w.Unapply, w.SaveNew, w.Update);
        CheckRow(w.OnlyPending, w.OnlyPersonal, w.OnlyMasked, w.OnlyKept,
            w.FirstSample, w.PreviousSample, w.SampleInput, w.NextSample, w.LastSample);
        Check(Gap(w.Layouts, w.ApplyLayout) <= 7 && Gap(w.LayoutLabel, w.Layouts) <= 7 &&
            w.Layouts.ActualWidth >= 90 && w.LayoutLabel.Text == "レイアウト", "Layout picker next to Apply");
        Check(w.DictionaryTab.Content.Equals("マスキング辞書") && w.ApplyGroup.Content.Equals("辞書適用") &&
            w.SaveGroup.Content.Equals("辞書更新") && !w.DictionaryPanel.NewGroup.IsVisible, "Dictionary commands");
        Check(w.Filters.ActualWidth <= w.Fields.ActualWidth &&
            Left(w.OnlyPending) >= Left(w.Fields) && Left(w.LastSample) + w.LastSample.ActualWidth <= Left(w.Editor),
            "Filters and sample controls fit");
        if (!w.Folders.IsVisible) return;
        CheckRow(w.Folders.Browse, w.Folders.Refresh, w.Folders.ClosePane);
        Check(w.Folders.Browse.Content is System.Windows.Shapes.Path && w.FolderSplitter.Focusable, "Folder button and keyboard splitter");
    }

    private static void CheckPickerCaption(ComboBox picker, string label)
    {
        var content = MainWindow.Descendant<ContentPresenter>(picker)!;
        var text = MainWindow.Descendant<TextBlock>(content)!;
        var measure = new TextBlock { Text = label, FontFamily = text.FontFamily, FontSize = text.FontSize };
        measure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Check(text.Text == label && content.ActualWidth + 1 >= measure.DesiredSize.Width,
            $"{picker.Name} caption needs {measure.DesiredSize.Width:F1}, got {content.ActualWidth:F1}");
    }

    private static async Task VerifySplitter(MainWindow w, RenderView render)
    {
        CheckWorkspaceLayout(w);
        double start = w.Folders.ActualWidth;
        var splitter = w.FolderSplitter;
        splitter.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w),
            Environment.TickCount, Key.Right) { RoutedEvent = Keyboard.KeyDownEvent });
        await render();
        Check(w.Folders.ActualWidth > start, "Right arrow widens the folder pane");
        double from = w.Folders.ActualWidth;
        splitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        splitter.RaiseEvent(new DragDeltaEventArgs(90, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        splitter.RaiseEvent(new DragCompletedEventArgs(90, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        await render("folder-resized");
        double resized = w.Folders.ActualWidth;
        Check(resized > from + 70, "Drag widens the folder pane");
        CheckWorkspaceLayout(w);
        w.Width = 960;
        w.Height = 610;
        await render("folder-small");
        Check(w.Folders.ActualWidth < resized && w.Document.ActualWidth >= 703, "Constrain pane in minimum size");
        CheckWorkspaceLayout(w);
        var originalEncoding = w.InputCode.SelectedValue;
        w.InputCode.SelectedIndex = w.InputCode.Items.Count - 1;
        await render("folder-toolbar-cp932");
        CheckWorkspaceLayout(w);
        CheckPickerCaption(w.InputCode, "CP932 (Shift_JIS)");
        CheckPickerCaption(w.Groups, "取引先共有用");
        w.InputCode.SelectedValue = originalEncoding;
        w.CompareTab.IsChecked = true;
        w.PreviewPanel.FilterBar.OnlyPersonal.IsChecked = true;
        await render("folder-compare-small");
        CheckPreviewToolbar(w.PreviewPanel);
        Check(w.PreviewPanel.Position.Capacity >= 2 && w.PreviewPanel.Position.Columns == 4,
            "Folder mode keeps the same two comparison rows and candidate columns");
        w.PreviewPanel.FilterBar.Reset();
        w.FieldsTab.IsChecked = true;
        w.Width = 1240;
        w.Height = 820;
        await render();
        Check(Math.Abs(w.Folders.ActualWidth - resized) < 1, "Restore user's width when space allows");
    }

    private static async Task VerifyLoad(MainWindow w, Workspace vm, TestDialogs dialogs, string root, RenderView render)
    {
        var before = vm.Data;
        var plan = vm.Plan();
        string path = dialogs.Path;
        dialogs.Path = Path.Combine(root, "読み込み試験.csv");
        using (var file = File.CreateText(dialogs.Path))
        {
            file.WriteLine("番号,名称");
            var block = string.Concat(Enumerable.Repeat("001,サンプル\n", 10000));
            for (int i = 0; i < 160; i++) file.Write(block);
        }
        void CheckReading() => Check(w.Busy.IsVisible && !w.Shade.IsVisible && w.Shell.IsEnabled &&
            !w.Shell.IsHitTestVisible, "No dimming or interaction while reading");
        OpenFromMenu(w);
        CheckReading();
        Click(w.CloseFile);
        Check(ReferenceEquals(before, vm.Data), "A second action cannot close a document during a load");
        var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w),
            Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        w.RaiseEvent(escape);
        await render();
        Check(escape.Handled && w.Status.Text.Contains("キャンセル") && w.Shell.IsHitTestVisible &&
            ReferenceEquals(before, vm.Data) && plan.SequenceEqual(vm.Plan()), "Escape works before progress card appears");
        OpenFromMenu(w);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (w.Busy.IsVisible && (!w.ProgressCard.IsVisible || w.Progress.IsIndeterminate))
            await Task.Delay(10, timeout.Token);
        CheckReading();
        Check(w.Progress.IsVisible && w.Cancel.IsVisible && w.Counts.Text.Contains('%'), "Large file progress");
        Click(w.Cancel);
        await render();
        Check(w.Shell.IsHitTestVisible && !w.Busy.IsVisible && ReferenceEquals(before, vm.Data) && plan.SequenceEqual(vm.Plan()),
            "Cancel restores previous file");
        File.WriteAllText(dialogs.Path, "番号,名称\n1,2,3\n");
        OpenFromMenu(w);
        await render();
        Check(!w.Busy.IsVisible && w.Shell.IsHitTestVisible && ReferenceEquals(before, vm.Data) &&
            plan.SequenceEqual(vm.Plan()) && dialogs.LastNotification.Contains("列"), "Invalid data leaves the old document in place");
        dialogs.Path = path;
    }
}
