using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.Tests;

public sealed class AcceptanceTests : FileTests
{
    [Fact]
    public void DistributedExamples()
    {
        string Example(string name) => Path.Combine(AppContext.BaseDirectory, "samples", name);
        var layout = LayoutStore.Import(Example("customer-rules.json"));
        var original = CsvService.Inspect(Example("customers.csv"));
        var target = FileAt("masked.csv");
        var plan = Mapping.Apply(layout, original.Headers);
        Assert.All(plan, a => Assert.Equal(Origin.Exact, a.Origin));
        CsvService.Export(original, plan, new(target));
        var output = CsvService.Inspect(target);
        Assert.Equal(3, output.Rows);
        Assert.Equal(["＊＊＊＊＊＊＊＊", "サンプル", "2000/01/01", "000-0000", "090-****-0001", "", "法人", ""], output.Sample[0]);
        Assert.Equal("****", output.Sample[2][4]);
        var changed = CsvService.Inspect(Example("customers-reordered.csv"));
        var candidates = Mapping.Apply(layout, changed.Headers);
        Assert.Equal(4, candidates.Count(c => c.Origin == Origin.Candidate));
        Assert.Equal(2, candidates.Count(c => c.Origin == Origin.Conflict));
        Assert.Single(candidates, c => c.Origin == Origin.New);
        Assert.Throws<UserError>(() => CsvService.Export(changed, candidates, new(target), true));
        Assert.Equal(output.Digest, CsvService.Inspect(target).Digest);
    }

    [Fact]
    public void QuotedLeadingBomIsAHeaderCharacter()
    {
        var source = FileAt("bom.csv");
        var destination = FileAt("out.csv");
        File.WriteAllText(source, "\"\uFEFFName\",code\n1,2");
        var preview = CsvService.Inspect(source);
        var plan = preview.Headers.Select(h => new Assignment(h, new(Method.Keep, new()), Origin.Manual)).ToArray();
        CsvService.Export(preview, plan, new(destination));
        Assert.Equal(preview.Headers, CsvService.Inspect(destination).Headers);
    }

    [Fact]
    public void RandomizedStringsSurviveBufferBoundaries()
    {
        var random = new Random(24);
        string[] alphabet = ["a", "A", "氏", "😀", "０", ",", "\"", "\n", "\r", "\r\n", " ", "\t", "001"];
        string MakeCell() => string.Concat(Enumerable.Range(0, random.Next(50)).Select(_ => alphabet[random.Next(alphabet.Length)]));
        var rows = Enumerable.Range(0, 400).Select(_ => new[] { MakeCell(), MakeCell(), MakeCell() }).ToArray();
        rows[0][1] = new string('漢', 65530) + "\"\n," + new string('字', 65536);
        string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        var source = FileAt("random.csv");
        var target = FileAt("out.csv");
        File.WriteAllText(source, "a,b,c\n" + string.Join("\n", rows.Select(row => string.Join(",", row.Select(Quote)))));
        var preview = CsvService.Inspect(source, sampleSize: 400);
        var plan = preview.Headers.Select(h => new Assignment(h, new(Method.Keep, new()), Origin.Manual)).ToArray();
        CsvService.Export(preview, plan, new(target));
        var result = CsvService.Inspect(target, sampleSize: 400);
        Assert.Equal(rows.Length, result.Sample.Length);
        for (int i = 0; i < rows.Length; i++) Assert.Equal(rows[i], result.Sample[i]);
    }
}
