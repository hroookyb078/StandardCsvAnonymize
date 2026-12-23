using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using StandardCsvAnonymize.App;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

internal static partial class Program
{
    private static void VerifyLongPositions()
    {
        var pos = new PreviewPosition();
        const long count = 4_000_000_001;
        pos.Reset(count, Layout.MaxColumns);
        pos.Resize(960, 360);
        pos.Select(3_100_000_000, 1536, alignRow: true, alignColumn: true);
        Check(pos.First == 3_100_000_000 && pos.StartColumn == 1536, "Record numbers are not truncated to Int32");
        pos.Select(count, 2047);
        pos.Resize(704, 120);
        Check(pos.Last == count && pos.EndColumn == 2047, "Remain at the last cell on resize");
        var target = pos.MaxLeft - 24;
        pos.Scroll(pos.First, target);
        pos.Resize(704, 120);
        Check(pos.Left == target, "The highlighted column must not pull the scrollbar back to the end");
        pos.Select(1, 0);
        pos.ResizeColumn(0, 5000);
        Check(pos.First == 1 && pos.StartColumn == 0 && pos.Width(0) == 1200, "Cap a resized column");
        pos.Reset(0, 1);
        pos.Resize(900, 400);
        Check(pos.Last == 0 && pos.Left == 0 && pos.First == 1 && pos.EndColumn == 0, "Reset between documents");
    }

    private static async Task VerifyFullPreview(string root, RenderView render)
    {
        VerifyLongPositions();
        var profile = new SettingsProfile(Path.Combine(root, "preview"));
        profile.Save(profile.Defaults with { SampleSize = 1 });
        var path = Path.Combine(profile.Folder, "閲覧テスト.csv");
        string[] headers = Enumerable.Range(1, 31).Select(i => i is 2 or 16 or 31 ? "注文番号" : $"項目{i:D2}").ToArray();
        using (var writer = File.CreateText(path))
        {
            writer.WriteLine(string.Join(',', headers));
            for (int r = 1; r <= 1207; r++)
                writer.WriteLine(string.Join(',', Enumerable.Range(1, 31).Select(c =>
                    c == 4 ? "\"備考\r\n続き\"" : $"R{r:D4}-{c:D2}")));
        }
        bool offline = false, wait = false;
        using var gate = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new StorageAccess(p =>
        {
            if (p != path) return StorageState.Local;
            if (Volatile.Read(ref wait))
            {
                started.TrySetResult();
                gate.Wait(TimeSpan.FromSeconds(10));
            }
            return Volatile.Read(ref offline) ? StorageState.Disconnected : StorageState.Remote;
        });
        var dialogs = new TestDialogs { Path = path };
        var w = new MainWindow(profile.Folder, dialogs, storage)
        {
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Top = -12000, Left = -12000, Width = 1260, Height = 815
        };
        var vm = (Workspace)w.DataContext;
        var view = w.PreviewPanel;
        var pos = view.Position;
        w.Show();
        await render(null, w);
        Click(w.OpenFirst);
        await render(null, w);
        Check(vm.SampleCount == 1207 && vm.Data?.Sample.Length == 1, "All records available independently of the HMAC sample");
        Click(w.LastSample);
        await render(null, w);
        Check(vm.SampleNumber == 1207 && w.SampleInput.Text == "1207" && vm.Fields[^1].Before == "R1207-31" &&
            w.Editor.Before.Text == "R1207-01" && w.Editor.BeforeLabel.Text.Contains($"{1207:N0}"),
            "A one-row legacy sample does not limit the last field record");
        w.Fields.SelectAll();
        w.Editor.Methods.SelectedValue = Method.MaskCharacters;
        w.Editor.Character.Text = "*";
        Click(w.Editor.Commit);
        w.CompareTab.IsChecked = true;
        await render(null, w);
        Check(pos.First == 1 && pos.Total == 1207 && view.Table.Displayed(1, 3) == "備考 ↵ 続き" &&
            view.Bottom.Displayed(1, 1) == "********", "Start with all rows available and show a quoted newline");
        void Go(string value)
        {
            view.RowInput.Text = value;
            Click(view.Go);
        }
        foreach (var invalid in new[] { "0", "-5", "1208", "1.25", "99999999999999999999", "" })
        {
            Go(invalid);
            Check(view.Message.Text.Contains("行番号") && pos.First == 1, "Reject invalid row numbers without moving");
        }
        Go("967");
        view.HeaderInput.Text = "missing";
        Check(!view.Next.IsEnabled && !view.Previous.IsEnabled && view.Matches.Text.Contains("該当なし"), "No column match");
        view.HeaderInput.Text = "注文";
        Click(view.Next);
        Click(view.Next);
        await render("all-records", w);
        Check(pos.First == 967 && pos.Column == 15 && view.Matches.Text == "2 / 3" &&
            view.Table.Displayed(967, 15) == "R0967-16" && view.Bottom.Displayed(967, 15) == "********" &&
            view.Table.Displayed(967, -1) == view.Bottom.Displayed(967, -1) && view.Range.Text.Contains("1,207"),
            "Go to the second duplicate column outside the legacy sample");
        Click(view.Previous);
        Click(view.Previous);
        Check(pos.Column == 30, "Previous wraps around duplicate columns");
        Click(view.Next);
        Check(pos.Column == 1, "Next wraps around duplicate columns");
        Click(view.Next);
        await render(null, w);
        var left = pos.Left;
        w.OriginalTab.IsChecked = true;
        await render(null, w);
        Check(pos.First == 967 && pos.Left == left && !view.Bottom.IsVisible &&
            view.Table.Displayed(967, 15) == "R0967-16", "Preserve both axes in original mode");
        w.FieldsTab.IsChecked = true;
        await render(null, w);
        Check(view.Table.Children.Count == 0 && view.Bottom.Children.Count == 0, "No stale cells while editing");
        w.Fields.UnselectAll();
        w.Fields.SelectedIndex = 15;
        w.Editor.Methods.SelectedValue = Method.FixedValue;
        w.Editor.Fixed.Text = "ﾃｽﾄ";
        Click(w.Editor.Commit);
        w.MaskedTab.IsChecked = true;
        await render("all-records-masked", w);
        Check(pos.First == 967 && pos.Left == left && view.Table.Displayed(967, 15) == "ﾃｽﾄ",
            "Keep the location while discarding obsolete converted values");
        w.CompareTab.IsChecked = true;
        await render(null, w);
        var grip = view.Bottom.Children.OfType<Thumb>().First();
        double old = pos.Width(15);
        grip.RaiseEvent(new DragDeltaEventArgs(48, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        await render(null, w);
        Check(pos.Width(15) == old + 48 && view.Table.Displayed(967, 15) == "R0967-16" &&
            view.Bottom.Displayed(967, 15) == "ﾃｽﾄ", "Resize a column in both tables");
        void Wheel(int delta)
        {
            view.Bottom.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
                { RoutedEvent = Mouse.PreviewMouseWheelEvent });
        }
        Wheel(-120);
        await render(null, w);
        Check((pos.First > 967 || SystemParameters.WheelScrollLines == 0) &&
            view.Table.Displayed(pos.First, -1) == view.Bottom.Displayed(pos.First, -1), "Wheel on bottom controls both panes");

        view.Shortcut(Key.End);
        await render("all-records-end", w);
        Check(pos.Last == 1207 && pos.EndColumn == 30 && view.Table.Displayed(1207, 30) == "R1207-31" &&
            view.Bottom.Displayed(1207, 30) == "********", "Last row and last column in comparison");
        view.Horizontal.Value -= 36;
        await render(null, w);
        Check(Math.Abs(pos.Left - (pos.MaxLeft - 36)) < 0.01, "Fine-grained scrolling away from the last column");
        view.Shortcut(Key.End);
        w.OriginalTab.IsChecked = true;
        await render(null, w);
        w.CompareTab.IsChecked = true;
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        await render("all-records-small", w);
        Check(view.Table.Displayed(1207, 30) == "R1207-31" && view.Bottom.Displayed(1207, 30) == "********" &&
            view.Matches.TranslatePoint(new Point(view.Matches.ActualWidth, 0), view).X <= view.ActualWidth,
            "Keep the last record in view across tab and window size changes");
        view.Shortcut(Key.Home);
        await render(null, w);
        Check(pos.First == 1 && pos.Left == 0 && view.Table.Displayed(1, 0) == "R0001-01", "Return to first cell");

        // Connection state is injected, so the test never contacts an actual share.
        offline = true;
        Go("876");
        await render(null, w);
        Check(view.Retry.IsVisible && view.NoticeText.Text.Contains("接続") && !view.NoticeText.Text.Contains(path) &&
            view.Table.Displayed(876, 0) == "…" && !view.Loading && vm.Loaded, "No stale content or path leak on disconnection");
        offline = false;
        Click(view.Retry);
        await render(null, w);
        Check(!view.Notice.IsVisible && view.Table.Displayed(876, 0) == "R0876-01", "Recover and retry at the same row");

        wait = true;
        Go("1120");
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(6));
            Check(view.Loading && w.Shell.IsEnabled, "Pending read leaves the UI responsive");
            Go("333");
            w.MaskedTab.IsChecked = true;
        }
        finally
        {
            wait = false;
            gate.Set();
        }
        await render(null, w);
        Check(pos.First == 333 && view.Table.Displayed(333, 0) == "********" && !view.Notice.IsVisible,
            "A delayed original read cannot overwrite a newer masked view");

        w.FieldsTab.IsChecked = true;
        w.Fields.UnselectAll();
        w.Fields.SelectedIndex = 0;
        w.Editor.Methods.SelectedValue = Method.HmacSha256;
        Click(w.Editor.Commit);
        w.MaskedTab.IsChecked = true;
        await render(null, w);
        var hash = vm.Key.Hash("R0333-01");
        Check(view.Table.Displayed(333, 0) == hash, "Apply HMAC outside the sample");
        w.FieldsTab.IsChecked = true;
        Check(vm.SampleNumber == 1207 && vm.Fields[0].After == vm.Key.Hash("R1207-01") &&
            w.Editor.After.Text == vm.Fields[0].After, "Field examples keep their own position and current key");
        using (var replacement = new SessionKey()) w.Editor.Secret.Text = replacement.Reveal();
        Click(w.Editor.Commit);
        w.MaskedTab.IsChecked = true;
        await render(null, w);
        Check(view.Table.Displayed(333, 0) == vm.Key.Hash("R0333-01") && vm.Key.Hash("R0333-01") != hash,
            "A key change invalidates converted cells, even for cached source rows");

        File.AppendAllText(path, "changed");
        Go("888");
        await render(null, w);
        Check(view.Notice.IsVisible && view.NoticeText.Text.Contains("変更") && !view.NoticeText.Text.Contains(path),
            "Stop displaying a changed file");
        Click(w.CloseFile);
        await render(null, w);
        Check(view.Table.Children.Count == 0 && view.HeaderInput.Text == "" && view.RowInput.Text == "" && !view.Loading,
            "Closing clears preview state");
        File.WriteAllText(path, "一列,二列");
        Click(w.OpenFirst);
        await render(null, w);
        Check(vm.SampleNumber == 0 && !w.SampleInput.IsEnabled && !w.FirstSample.IsEnabled && !w.NextSample.IsEnabled &&
            !w.PreviousSample.IsEnabled && !w.LastSample.IsEnabled && w.Editor.BeforeLabel.Text.Contains("データなし"),
            "No navigation or stale examples in a header-only document");
        w.CompareTab.IsChecked = true;
        await render("header-only", w);
        Check(pos.Total == 0 && !view.Go.IsEnabled && view.NoticeText.Text.Contains("データ行はありません") &&
            view.Table.Displayed(0, 1) == "2. 二列" && !view.Retry.IsVisible, "Empty file still shows headers");
        w.Close();
    }
}
