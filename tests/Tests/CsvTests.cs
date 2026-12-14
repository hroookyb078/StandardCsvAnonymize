using System.Runtime.InteropServices;
using System.Text;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.Tests;

public abstract class FileTests : IDisposable
{
    protected readonly string Folder = Directory.CreateTempSubdirectory("standardcsv-test-").FullName;
    protected string FileAt(string name) => Path.Combine(Folder, name);
    public void Dispose() => Directory.Delete(Folder, true);
}

public class CsvTests : FileTests
{
    private string Source => FileAt("input.csv");
    private string Target => FileAt("masked.csv");
    private static Assignment[] Plan(Preview p, Method method = Method.Keep) =>
        p.Headers.Select(h => new Assignment(h, new Rule(method, new()), Origin.Manual)).ToArray();

    [Theory]
    [InlineData(CsvEncoding.Cp932)]
    [InlineData(CsvEncoding.Utf8)]
    [InlineData(CsvEncoding.Utf8Bom)]
    public void RoundTrip(CsvEncoding code)
    {
        var enc = code == CsvEncoding.Cp932 ? CodePagesEncodingProvider.Instance.GetEncoding(932)! :
            new UTF8Encoding(code == CsvEncoding.Utf8Bom);
        File.WriteAllText(Source, "\"氏名\",番号,メモ,空欄\r\n\"テスト,名\",0001,\"a\"\"b\nc\",\n次,12345678901234567890,,", enc);
        var p = CsvService.Inspect(Source);
        Assert.Equal(code, p.Encoding);
        Assert.Equal("氏名", p.Headers[0]);
        Assert.Equal(["テスト,名", "0001", "a\"b\nc", ""], p.Sample[0]);
        Assert.Equal(2, p.Rows);
        Assert.True(p.MixedEndings);
        var plan = Plan(p);
        plan[0] = plan[0] with { Rule = new(Method.FixedValue, new(Value: "伏,字\"")) };
        var result = CsvService.Export(p, plan, new(Target));
        Assert.Equal(2, result.Rows);
        var output = CsvService.Inspect(Target);
        Assert.Equal(code, output.Encoding);
        Assert.Equal(p.Headers, output.Headers);
        Assert.True(output.MixedEndings);
        Assert.Equal(["伏,字\"", "0001", "a\"b\nc", ""], output.Sample[0]);
        Assert.Equal("12345678901234567890", output.Sample[1][1]);
        Assert.DoesNotContain("テスト", File.ReadAllText(Target, enc));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a,   \n1,2")]
    [InlineData("a,b\n1,2\n3")]
    [InlineData("a\n1\n\"abc")]
    [InlineData("a\n1\n\"a\" x")]
    [InlineData("a\n1\nb\"c")]
    [InlineData("a\n1\nx\0y")]
    public void RejectsInvalidRowsEvenBeyondSample(string text)
    {
        File.WriteAllText(Source, text);
        Assert.Throws<UserError>(() => CsvService.Inspect(Source, sampleSize: 1));
    }

    [Fact]
    public void SingleColumnAndExplicitEncoding()
    {
        File.WriteAllText(Source, "ID\r001\r\rx\r=1+1");
        var p = CsvService.Inspect(Source, CsvEncoding.Cp932, 2);
        Assert.Equal(4, p.Rows);
        Assert.Equal(2, p.Sample.Length);
        Assert.Equal("", p.Sample[1][0]);
        var r = CsvService.Export(p, Plan(p), new(Target), options: new(CsvEncoding.Utf8Bom, LineEnding.Lf));
        Assert.Equal(1, r.FormulaCells);
        Assert.Equal("ID\n001\n\"\"\nx\n=1+1", File.ReadAllText(Target));
        Assert.Equal(CsvEncoding.Utf8Bom, CsvService.Inspect(Target).Encoding);
    }

    [Fact]
    public void HeaderOnly()
    {
        File.WriteAllText(Source, "ID");
        var p = CsvService.Inspect(Source);
        Assert.Empty(p.Sample);
        Assert.Equal(0, CsvService.Export(p, Plan(p), new(Target)).Rows);
        Assert.Equal("ID", File.ReadAllText(Target));
    }

    [Fact]
    public void EncodingFailureLeavesOldFileAndNoTemporaryData()
    {
        File.WriteAllText(Source, "a,b\n001,secret\n2,🚲");
        File.WriteAllText(Target, "old");
        var p = CsvService.Inspect(Source);
        var error = Assert.Throws<UserError>(() => CsvService.Export(p, Plan(p), new(Target), true, new(CsvEncoding.Cp932)));
        Assert.DoesNotContain("secret", error.Message);
        Assert.DoesNotContain("🚲", error.Message);
        Assert.Equal("old", File.ReadAllText(Target));
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp"));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newName, string existing, IntPtr reserved);

    [Fact]
    public void BlocksSameFileHardLinksOverwriteAndLateChanges()
    {
        string alias = FileAt("alias.csv");
        File.WriteAllText(Source, "ID\n001");
        Assert.True(CreateHardLink(alias, Source, IntPtr.Zero));
        var p = CsvService.Inspect(Source);
        var plan = Plan(p, Method.Blank);
        Assert.Throws<UserError>(() => CsvService.Export(p, plan, new(Source.ToUpperInvariant()), true));
        Assert.Throws<UserError>(() => CsvService.Export(p, plan, new(alias), true));
        File.WriteAllText(Target, "old");
        var destination = new Destination(Target);
        Assert.Throws<UserError>(() => CsvService.Export(p, plan, destination));
        File.WriteAllText(Target, "new content");
        Assert.Throws<UserError>(() => CsvService.Export(p, plan, destination, true));
        Assert.Equal("ID\n001", File.ReadAllText(Source));
        File.WriteAllText(Source, "ID\n002");
        Assert.Throws<UserError>(() => CsvService.Export(p, plan, new(Target), true));
        Assert.Equal("new content", File.ReadAllText(Target));
    }

    [Fact]
    public void BlocksUnsetCandidateAndCancelledRuns()
    {
        File.WriteAllText(Source, "ID\n001");
        var p = CsvService.Inspect(Source);
        Assert.Throws<UserError>(() => CsvService.Export(p, Plan(p, Method.Unset), new(Target)));
        Assert.Throws<UserError>(() => CsvService.Export(p, [Plan(p)[0] with { Origin = Origin.Candidate }], new(Target)));
        Assert.Throws<OperationCanceledException>(() => CsvService.Export(p, Plan(p), new(Target), token: new(true)));
        Assert.False(File.Exists(Target));
    }
}
