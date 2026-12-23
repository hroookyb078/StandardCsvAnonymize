using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using StandardCsvAnonymize.App;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

internal static partial class Program
{
    // Run each shape in a new process so peak working sets are independent.
    private static async Task MeasurePreview(string root, bool wide, bool fieldsOnly)
    {
        int rows = wide ? 2048 : 1_000_000;
        string[] headers = wide ? Enumerable.Range(1, 2048).Select(i => $"明細{i:D4}").ToArray() :
            ["注文ID", "商品名", "区分", "地域", "備考"];
        var path = Path.Combine(root, "generated.csv");
        using (var writer = new StreamWriter(path, false, new UTF8Encoding(true), 65536))
        {
            writer.WriteLine(string.Join(',', headers));
            if (wide)
            {
                string[] suffixes = Enumerable.Range(1, headers.Length).Select(i => $"-{i:D4}").ToArray();
                for (int n = 1; n <= rows; n++)
                {
                    string prefix = n.ToString("D4");
                    for (int col = 0; col < suffixes.Length; col++)
                    {
                        if (col != 0) writer.Write(',');
                        writer.Write(prefix);
                        writer.Write(suffixes[col]);
                    }
                    writer.WriteLine();
                }
            }
            else
            {
                for (int n = 1; n <= rows; n++)
                {
                    writer.Write(n.ToString("D10"));
                    writer.WriteLine(",架空の商品データ,分類００１,テスト地域,\"複数行の確認\nカンマ,二重引用符\"\"を含む\"");
                }
            }
        }
        var profile = new SettingsProfile(root);
        profile.Save(profile.Defaults);
        var plan = headers.Select((h, i) => new Assignment(h, !wide && i == 0 ?
            new(Method.HmacSha256, new()) : new(Method.MaskCharacters, new("*")), Origin.Manual)).ToArray();
        new LayoutStore(profile.Defaults.LayoutFolder).Save(Mapping.Create("検証", headers, plan));
        var dialogs = new TestDialogs { Path = path };
        var w = new MainWindow(root, dialogs)
        {
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Top = -12000, Left = -12000, Width = 1280, Height = 800
        };
        var vm = (Workspace)w.DataContext;
        var view = w.PreviewPanel;
        async Task Settle()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            do
            {
                await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                w.UpdateLayout();
                if (!view.Loading && !w.SampleLoading && !w.Busy.IsVisible) return;
                await Task.Delay(1, timeout.Token);
            } while (true);
        }
        async Task<double> Time(Action start)
        {
            var timer = Stopwatch.StartNew();
            start();
            await Settle();
            return timer.Elapsed.TotalMilliseconds;
        }
        static string Stats(List<double> values)
        {
            values.Sort();
            return FormattableString.Invariant($"n={values.Count} median={values[values.Count / 2]:F1}ms p95={values[(int)Math.Ceiling(values.Count * 0.95) - 1]:F1}ms max={values[^1]:F1}ms");
        }
        string Expected(int n, int c) => wide ? $"{n:D4}-{c + 1:D4}" : n.ToString("D10");
        void VerifyPair(int n, int c)
        {
            var value = Expected(n, c);
            Check(view.Table.Displayed(n, c) == value && view.Bottom.Displayed(n, c) ==
                (wide ? "*********" : vm.Key.Hash(value)), "Displayed comparison pair must match the requested record");
        }
        w.Show();
        await Settle();
        long initial = GC.GetTotalMemory(true);
        double open = await Time(() => Click(w.OpenFirst));
        Check(vm.Data?.Rows == rows && vm.Fields.Length == headers.Length && vm.Ready, "Benchmark file and exact layout");
        if (fieldsOnly)
        {
            Console.WriteLine(FormattableString.Invariant($"rows={rows} cols={headers.Length} bytes={vm.Data!.Bytes} open={open:F1}ms"));
            // Measure the very first jump before any preview has warmed the page cache.
            void VerifyFieldRecord(int n)
            {
                var first = Expected(n, 0);
                var last = wide ? Expected(n, headers.Length - 1) : "複数行の確認 ↵ カンマ,二重引用符\"を含む";
                Check(vm.SampleNumber == n && w.SampleInput.Text == n.ToString(CultureInfo.InvariantCulture) &&
                    w.Editor.Before.Text == first && vm.Fields[0].Before == first && vm.Fields[^1].Before == last &&
                    w.Editor.After.Text == (wide ? "*********" : vm.Key.Hash(first)) && w.Editor.After.Text == vm.Fields[0].After,
                    "Field editor number, first/last column, and converted value must agree");
            }
            double fieldLast = await Time(() => Click(w.LastSample));
            VerifyFieldRecord(rows);
            Check(w.SampleInput.ExtentWidth <= w.SampleInput.ViewportWidth + 1, "Display the full final record number");
            Check(!w.NextSample.IsEnabled && !w.LastSample.IsEnabled && w.SampleInput.IsEnabled,
                "Correct navigation state at the final record");
            var previous = new List<double>();
            for (int i = 1; i <= 40; i++)
            {
                previous.Add(await Time(() => Click(w.PreviousSample)));
                VerifyFieldRecord(rows - i);
            }
            var direct = new List<double>();
            for (int i = 1; i <= 40; i++)
            {
                int n = 51 + (int)((long)i * (wide ? 797 : 381961) % (rows - 50));
                direct.Add(await Time(() => EnterRecord(w, n.ToString(CultureInfo.InvariantCulture))));
                VerifyFieldRecord(n);
            }
            double fieldFirst = await Time(() => Click(w.FirstSample));
            VerifyFieldRecord(1);
            Check(!w.PreviousSample.IsEnabled && !w.FirstSample.IsEnabled && dialogs.Notifications.Count == 0 &&
                vm.Data.Sample.Length <= profile.Defaults.SampleSize && !vm.Dirty, "Navigation is read-only and keeps the original sample");
            var right = new List<double>();
            var method = w.MethodColumn.GetCellContent(vm.Fields[0]);
            for (int i = 1; i <= 100; i++)
            {
                right.Add(await Time(() => method.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(w), Environment.TickCount, Key.Right)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent })));
                VerifyFieldRecord(i + 1);
            }
            Check(w.Fields.CurrentColumn == w.MethodColumn && !vm.Dirty && dialogs.Notifications.Count == 0,
                "Repeated keyboard commands keep the method column selected");
            using var fieldProcess = Process.GetCurrentProcess();
            Console.WriteLine(FormattableString.Invariant($"fields last={fieldLast:F1}ms first={fieldFirst:F1}ms peakWorkingSet={fieldProcess.PeakWorkingSet64 / 1048576.0:F1}MiB"));
            Console.WriteLine("fields previous " + Stats(previous));
            Console.WriteLine("fields jump " + Stats(direct));
            Console.WriteLine("fields right " + Stats(right));
            w.Close();
            return;
        }
        double compare = await Time(() => w.CompareTab.IsChecked = true);
        VerifyPair(1, 0);
        Console.WriteLine(FormattableString.Invariant($"rows={rows} cols={headers.Length} bytes={vm.Data!.Bytes} open={open:F1}ms compare={compare:F1}ms pages={vm.Data.Index!.Pages.Length}"));
        var jumps = new List<double>();
        var vertical = new List<double>();
        var columns = new List<double>();
        for (int i = 0; i < 40; i++)
        {
            int n = 1 + (int)((long)i * (wide ? 797 : 381961) % (rows - 40));
            jumps.Add(await Time(() =>
            {
                view.RowInput.Text = n.ToString(CultureInfo.InvariantCulture);
                Click(view.Go);
            }));
            VerifyPair(n, 0);
        }
        Console.WriteLine("rowJump " + Stats(jumps));
        await Time(() => view.Shortcut(Key.Home));
        for (int i = 1; i <= 100; i++)
        {
            vertical.Add(await Time(() => view.Vertical.Value = i * 3));
            VerifyPair(i * 3 + 1, 0);
        }
        Console.WriteLine("scroll3 " + Stats(vertical));
        if (wide)
        {
            for (int i = 1; i <= 40; i++)
            {
                int c = (i * 127) % headers.Length;
                columns.Add(await Time(() =>
                {
                    view.HeaderInput.Text = headers[c];
                    Click(view.Next);
                }));
                VerifyPair(301, c);
            }
            Console.WriteLine("columnJump " + Stats(columns));
        }
        double end = await Time(() => view.Shortcut(Key.End));
        VerifyPair(rows, wide ? headers.Length - 1 : 0);
        int elements = view.Table.Children.Count + view.Bottom.Children.Count;
        Check(elements < 1000 && dialogs.Notifications.Count == 0, "Bound WPF element count and avoid error dialogs");
        long kept = GC.GetTotalMemory(true) - initial;
        using var process = Process.GetCurrentProcess();
        Console.WriteLine(FormattableString.Invariant($"last={end:F1}ms cellsAndGrips={elements} managedDelta={kept / 1048576.0:F1}MiB peakWorkingSet={process.PeakWorkingSet64 / 1048576.0:F1}MiB"));
        w.Close();
    }
}
