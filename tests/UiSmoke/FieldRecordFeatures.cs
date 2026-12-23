using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using StandardCsvAnonymize.App;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

internal static partial class Program
{
    private static void EnterRecord(MainWindow w, string value, Key key = Key.Enter)
    {
        w.SampleInput.Text = value;
        w.SampleInput.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w),
            Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    private static async Task VerifyFieldRecords(string root, RenderView render)
    {
        var profile = new SettingsProfile(Path.Combine(root, "field-records"));
        profile.Save(profile.Defaults);
        var path = Path.Combine(profile.Folder, "レコード移動.csv");
        var other = Path.Combine(profile.Folder, "別のCSV.csv");
        File.WriteAllText(other, "商品番号,商品名,備考\nX0001,別のファイル,新規");
        var rows = Enumerable.Range(1, 153).Select(i =>
            $"P{i:D4},商品{i:D4},\"備考{i:D4}\r\n\"\"確認,用\"\"\"");
        File.WriteAllText(path, "商品番号,商品名,備考\r\n" + string.Join("\r\n", rows),
            CodePagesEncodingProvider.Instance.GetEncoding(932)!);

        bool offline = false;
        using var gate = new ManualResetEventSlim(true);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new StorageAccess(p =>
        {
            if (p != path) return StorageState.Local;
            if (!gate.IsSet)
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
        w.Show();
        await render(null, w);
        Click(w.OpenFirst);
        await render(null, w);
        Check(vm.Data is { Sample.Length: 50, Rows: 153, Encoding: CsvEncoding.Cp932 } &&
            vm.SampleNumber == 1 && w.SampleInput.Text == "1" && !w.FirstSample.IsEnabled &&
            !w.PreviousSample.IsEnabled && w.NextSample.IsEnabled && w.LastSample.IsEnabled,
            "Full CP932 record navigation starts at the first data record");
        var hmacSample = vm.Data!.Sample;
        DataGridCell Cell(DataGridColumn column)
        {
            DependencyObject? item = column.GetCellContent(vm.Fields[0]);
            while (item != null && item is not DataGridCell) item = VisualTreeHelper.GetParent(item);
            return item as DataGridCell ?? throw new InvalidOperationException("Missing field cell");
        }
        bool Press(UIElement target, Key key)
        {
            var input = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w),
                Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            target.RaiseEvent(input);
            return input.Handled;
        }
        var method = Cell(w.MethodColumn);
        Check(Press(method, Key.Left) && vm.SampleNumber == 1 && !w.SampleLoading, "Left stops at the first record");
        Press(Cell(w.Fields.Columns[3]), Key.Right);
        Press(w.Search, Key.Right);
        Press(w.SampleInput, Key.Right);
        Check(!w.SampleLoading && vm.SampleNumber == 1, "Other cells and text inputs do not navigate records");
        var menu = w.OpenMethods() ?? throw new InvalidOperationException("Missing methods menu");
        await render(null, w);
        Press((MenuItem)menu.Items[0], Key.Right);
        menu.IsOpen = false;
        await render(null, w);
        Check(vm.SampleNumber == 1 && !w.SampleLoading, "Method menu arrows are not record commands");
        w.Search.Text = "商品";
        w.Fields.SelectAll();
        w.Editor.Methods.SelectedValue = Method.FixedValue;
        w.Editor.Fixed.Text = "置換例";
        w.Editor.Reason.Text = "確認中";
        EnterRecord(w, "50");
        await render(null, w);
        Check(vm.SampleNumber == 50 && vm.Fields[0].Before == "P0050" && w.NextSample.IsEnabled, "Last cached row");
        method = Cell(w.MethodColumn);
        var selected = w.Fields.SelectedItems.Cast<FieldView>().ToArray();
        Press(w.Editor.Fixed, Key.Right);
        Check(!w.SampleLoading && vm.SampleNumber == 50, "Text editor arrows keep the selected record");
        Check(Press(method, Key.Right), "Right is consumed by the method cell");
        await render("field-record-51", w);
        Check(vm.SampleNumber == 51 && w.SampleInput.Text == "51" && w.Editor.Before.Text == "P0051" &&
            w.Editor.After.Text == "置換例" && w.Editor.Reason.Text == "確認中" && w.Editor.HasDraft &&
            w.Fields.SelectedItems.Count == 2 && w.Search.Text == "商品" && !vm.Dirty,
            "Cross the legacy sample boundary with filter, multiple selection and draft intact");
        Check(Press(method, Key.Left), "Left is consumed by the method cell");
        await render(null, w);
        Check(vm.SampleNumber == 50 && vm.Fields[1].Before == "商品0050" && w.Fields.CurrentColumn == w.MethodColumn &&
            selected.SequenceEqual(w.Fields.SelectedItems.Cast<FieldView>()) && w.Editor.HasDraft,
            "Return across row 50 without changing the method column, multiple selection or draft");
        Click(w.LastSample);
        await render(null, w);
        Check(vm.SampleNumber == 153 && w.SampleInput.Text == "153" && w.Editor.BeforeLabel.Text.Contains("153") &&
            w.Editor.Before.Text == "P0153" && vm.Fields[2].Before == "備考0153 ↵ \"確認,用\"" &&
            !w.NextSample.IsEnabled && !w.LastSample.IsEnabled && w.PreviousSample.IsEnabled,
            "Final CP932 logical record without trailing newline, including quoted CRLF and escaped quotes");
        Check(Press(method, Key.Right) && !w.SampleLoading && vm.SampleNumber == 153, "Right stops at the final record");
        Click(w.Editor.Commit);
        await render("field-record-last", w);
        Check(vm.Fields[0].After == "置換例" && vm.Fields[1].After == "置換例" && vm.Fields[0].Before == "P0153" &&
            w.Editor.Before.Text == "P0153" && vm.Dirty, "Rebuilding fields after commit preserves the displayed record");
        method = Cell(w.MethodColumn);
        method.Focus();
        var focused = Keyboard.FocusedElement;
        var originalSelection = w.Fields.SelectedItem;
        Press(method, Key.Left);
        await render(null, w);
        Check(vm.SampleNumber == 152 && w.Editor.Before.Text == "P0152" && w.Editor.After.Text == "置換例" &&
            w.Fields.CurrentColumn == w.MethodColumn && w.Fields.SelectedItem == originalSelection &&
            Keyboard.FocusedElement == focused, "Left after commit keeps focus, column selection and converted result");
        Press(method, Key.Right);
        await render(null, w);
        Check(vm.SampleNumber == 153 && w.SampleInput.Text == "153", "Right after commit returns to the final record");
        dialogs.Name = "末尾で保存";
        Click(w.SaveNew);
        await render(null, w);
        Check(!vm.Dirty && w.Unapply.IsEnabled && vm.Active != null, "Save partial layout at the last record");
        Click(w.Unapply);
        await render(null, w);
        Check(vm.Pending == 3 && vm.SampleNumber == 153 && vm.Fields[0].Before == "P0153" &&
            w.Editor.Before.Text == "P0153" && !w.NextSample.IsEnabled, "Detach layout without falling back to the sample");
        w.Layouts.SelectedIndex = 0;
        Click(w.ApplyLayout);
        await render(null, w);
        Check(vm.SampleNumber == 153 && w.Editor.Before.Text == "P0153" && w.Editor.After.Text == "置換例",
            "Apply layout at an uncached record");
        foreach (var invalid in new[] { "", "0", "-1", "154", "1.2", "9223372036854775808", "無効" })
        {
            EnterRecord(w, invalid);
            Check(!w.SampleLoading && vm.SampleNumber == 153 && w.Status.Text.Contains("レコード番号") &&
                w.Editor.Before.Text == "P0153", "Reject invalid record input without moving");
        }
        EnterRecord(w, "12", Key.Escape);
        Check(w.SampleInput.Text == "153" && vm.SampleNumber == 153, "Escape restores the actual record number");
        Click(w.FirstSample);
        await render(null, w);
        Check(!w.PreviousSample.IsEnabled && w.SampleInput.Text == "1" && w.Editor.Before.Text == "P0001" &&
            ReferenceEquals(hmacSample, vm.Data.Sample) && hmacSample.Length == 50 && hmacSample[^1][0] == "P0050",
            "First row and HMAC sample remain independent");

        gate.Reset();
        try
        {
            method = Cell(w.MethodColumn);
            Press(method, Key.Right);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Press(method, Key.Right);
            Click(w.NextSample);
            Press(method, Key.Left);
            Press(method, Key.Right);
            Check(w.SampleLoading && vm.SampleNumber == 1 && w.Shell.IsEnabled && w.SampleInput.Text == "1" &&
                w.Editor.Before.Text == "P0001", "Rapid clicks do not change labels ahead of a slow read");
        }
        finally { gate.Set(); }
        await render(null, w);
        Check(vm.SampleNumber == 4 && w.Editor.Before.Text == "P0004" && w.SampleInput.Text == "4",
            "Coalesced relative moves use the latest requested position");
        offline = true;
        Click(w.LastSample);
        await render(null, w);
        Check(dialogs.Notifications.Count == 1 && dialogs.LastNotification.Contains("接続") &&
            !dialogs.LastNotification.Contains(path) && !dialogs.LastNotification.Contains("P0004") &&
            vm.SampleNumber == 4 && w.SampleInput.Text == "4" && w.Editor.Before.Text == "P0004" && w.LastSample.IsEnabled,
            "Failed read keeps the last valid examples and allows retry without leaking values");
        offline = false;
        Click(w.LastSample);
        await render(null, w);
        Check(vm.SampleNumber == 153 && !vm.Dirty, "Retry at end after reconnection");
        File.AppendAllText(path, "changed");
        Click(w.PreviousSample);
        await render(null, w);
        Check(dialogs.Notifications.Count == 2 && dialogs.LastNotification.Contains("変更") &&
            !dialogs.LastNotification.Contains(path) && vm.SampleNumber == 153 && w.Editor.Before.Text == "P0153",
            "A changed source cannot supply a different row even from a cached page");

        started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        gate.Reset();
        try
        {
            Click(w.FirstSample);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            dialogs.Path = other;
            OpenFromMenu(w);
            await render(null, w);
            Check(vm.Data?.Path == other && !w.SampleLoading && !w.SampleInput.IsEnabled && !w.NextSample.IsEnabled &&
                !w.PreviousSample.IsEnabled && vm.SampleNumber == 1 && w.Editor.Before.Text == "X0001",
                "Switching CSV cancels a pending read and resets the selector for one row");
            method = Cell(w.MethodColumn);
            Check(Press(method, Key.Right) && Press(method, Key.Left) && !w.SampleLoading && vm.SampleNumber == 1,
                "Neither arrow moves a single-record CSV");
        }
        finally { gate.Set(); }
        await render(null, w);
        Check(dialogs.Notifications.Count == 2 && vm.SampleCount == 1 && vm.Fields[0].Before == "X0001",
            "No previous document completion may overwrite the current CSV");
        Click(w.CloseFile);
        Check(vm.Reader == null && vm.SampleCount == 0 && vm.SampleNumber == 0 && !w.SampleLoading,
            "Close releases the per-document reader");
        w.Close();
    }
}
