using System.Diagnostics;
using System.Text;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;
using Xunit.Abstractions;

namespace StandardCsvAnonymize.Tests;

public class StreamingTests(ITestOutputHelper log) : FileTests
{
    private sealed class Progress(Action<ProgressInfo> report) : IProgress<ProgressInfo>
    {
        public void Report(ProgressInfo value) => report(value);
    }

    [Fact]
    public void CancelDuringWritePreservesDestination()
    {
        var source = FileAt("input.csv");
        var target = FileAt("output.csv");
        File.WriteAllText(source, "a,b\nsecret,123\nsecret,456");
        File.WriteAllText(target, "original");
        using var cts = new CancellationTokenSource();
        var snapshot = CsvService.Inspect(source);
        var plan = snapshot.Headers.Select(h => new Assignment(h, new(Method.Blank, new()), Origin.Manual)).ToArray();
        var progress = new Progress(info =>
        {
            if (info.Rows != 1) return;
            Assert.Single(Directory.GetFiles(Folder, "*.tmp"));
            cts.Cancel();
        });
        Assert.Throws<OperationCanceledException>(() =>
            CsvService.Export(snapshot, plan, new(target), true, progress: progress, token: cts.Token));
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp"));
        Assert.Equal("original", File.ReadAllText(target));
        Assert.Equal("a,b\nsecret,123\nsecret,456", File.ReadAllText(source));
    }

    [Fact]
    public void DoesNotOverwriteNewerDestinationWhileProcessing()
    {
        var source = FileAt("input.csv");
        var target = FileAt("output.csv");
        File.WriteAllText(source, "id\n0001\n0002");
        var snapshot = CsvService.Inspect(source);
        Assignment[] plan = [new("id", new(Method.Blank, new()), Origin.Manual)];
        var progress = new Progress(info =>
        {
            if (info.Rows == 1) File.WriteAllText(target, "other");
        });
        Assert.Throws<UserError>(() => CsvService.Export(snapshot, plan, new(target), progress: progress));
        Assert.Equal("other", File.ReadAllText(target));
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp"));
    }

    [Fact]
    public void DetectsBadEncodingAndSizeLimits()
    {
        var path = FileAt("invalid.csv");
        File.WriteAllBytes(path, [0x41, 0x0a, 0x81]);
        Assert.Throws<UserError>(() => CsvService.Inspect(path));
        File.WriteAllText(path, "a\nあ", Encoding.Unicode);
        Assert.Throws<UserError>(() => CsvService.Inspect(path));
        File.WriteAllText(path, "a\n" + new string('x', 1048577));
        Assert.Throws<UserError>(() => CsvService.Inspect(path));
        File.WriteAllText(path, string.Join(',', Enumerable.Repeat("id", Layout.MaxColumns + 1)));
        Assert.Throws<UserError>(() => CsvService.Inspect(path));
    }

    [Fact]
    [Trait("Category", "Scale")]
    public void MillionRecords()
    {
        var path = FileAt("large.csv");
        const int count = 1_000_000;
        using (var file = new StreamWriter(path, false, new UTF8Encoding(true), 65536))
        {
            file.WriteLine("識別番号,氏名,電話番号,所在地,備考");
            for (int i = 0; i < count; i++)
            {
                file.Write(i.ToString("D10"));
                file.WriteLine(",テスト太郎,090-1234-5678,東京都サンプル区,\"複数行テスト\n2行目,引用符\"\"等\"");
            }
        }
        var stopwatch = Stopwatch.StartNew();
        var preview = CsvService.Inspect(path, sampleSize: 20);
        log.WriteLine($"size={preview.Bytes} scan={stopwatch.Elapsed.TotalSeconds:F2}s");
        Assert.Equal(count, preview.Rows);
        Assert.Equal(20, preview.Sample.Length);
        Rule[] rules = [new(Method.Keep, new()), new(Method.MaskCharacters, new("＊")),
            new(Method.Partial, new("*", Prefix: 4, Suffix: 5)), new(Method.FixedValue, new(Value: "ダミー")),
            new(Method.Blank, new())];
        var plan = preview.Headers.Select((h, i) => new Assignment(h, rules[i], Origin.Manual)).ToArray();
        var output = FileAt("output.csv");
        stopwatch.Restart();
        var result = CsvService.Export(preview, plan, new Destination(output));
        log.WriteLine($"export={stopwatch.Elapsed.TotalSeconds:F2}s peakWorkingSet={Process.GetCurrentProcess().PeakWorkingSet64 / 1048576}MiB");
        Assert.Equal(count, result.Rows);
        var check = CsvService.Inspect(output, sampleSize: 1);
        Assert.Equal(count, check.Rows);
        Assert.Equal(["0000000000", "＊＊＊＊＊", "090-****-5678", "ダミー", ""], check.Sample[0]);
        Assert.Equal("0000999999,＊＊＊＊＊,090-****-5678,ダミー,\"\"", File.ReadLines(output).Last());
    }
}
