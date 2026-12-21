using System.Security.Cryptography;
using System.Text;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.Tests;

public class CsvWindowTests : FileTests
{
    private string Source => FileAt("window.csv");

    [Theory]
    [InlineData(CsvEncoding.Utf8)]
    [InlineData(CsvEncoding.Utf8Bom)]
    [InlineData(CsvEncoding.Cp932)]
    public void ProjectedCellsAgreeWithValidatedRows(CsvEncoding encoding)
    {
        var random = new Random(813);
        string[] parts = ["", "0", "\"", ",", "\r", "\n", "\r\n", "表", "ｱｲ", "　", "あ", "\t", "xyz", "\\", "◆"];
        static string Quote(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        using (var writer = new StreamWriter(Source, false, CsvService.GetEncoding(encoding)))
        {
            writer.WriteLine("A,B,C,D,E,F,G,H");
            for (int row = 1; row <= 320; row++)
            {
                var fields = Enumerable.Range(0, 8).Select(i => (row + i) % 5 == 0 ? "" :
                    (row + i) % 4 == 0 ? "000100" : Quote(string.Concat(Enumerable.Range(0, random.Next(0, 26))
                        .Select(_ => parts[random.Next(parts.Length)])))).ToArray();
                if (row == 320) fields[^1] = "";
                writer.Write(string.Join(',', fields));
                if (row < 320) writer.Write(new[] { "\n", "\r", "\r\n" }[row % 3]);
            }
        }
        var p = CsvService.Inspect(Source, encoding, 500);
        var reader = new CsvWindowReader(p);
        Assert.Equal(320, p.Sample.Length);
        for (int i = 0; i < 8; i++)
        {
            var projected = reader.Read(1, 320, (_, r) => r, firstColumn: i, columnCount: 8 - i);
            for (int r = 0; r < p.Rows; r++) Assert.Equal(p.Sample[r][i..], projected[r]);
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.Read(1, 1, (_, r) => r, firstColumn: 8));
    }

    [Theory]
    [InlineData(CsvEncoding.Cp932)]
    [InlineData(CsvEncoding.Utf8)]
    [InlineData(CsvEncoding.Utf8Bom)]
    public void IndexLogicalRowsAndReadAcrossBoundaries(CsvEncoding encoding)
    {
        var enc = CsvService.GetEncoding(encoding);
        var rows = Enumerable.Range(1, 1099)
            .Select(i => new[] { i.ToString("D5"), $"表ソ,第{i}行\r\n\"引用\"\n次の行", "" }).ToArray();
        using (var writer = new StreamWriter(Source, false, enc))
        {
            writer.Write("\"番\n号\",メモ,空\r\n");
            for (int i = 0; i < rows.Length; i++)
            {
                writer.Write($"{rows[i][0]},\"{rows[i][1].Replace("\"", "\"\"")}\",");
                if (i < rows.Length - 1) writer.Write(new[] { "\r", "\n", "\r\n" }[i % 3]);
            }
        }
        var p = CsvService.Inspect(Source, sampleSize: 1);
        Assert.Equal(encoding, p.Encoding);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Source))), p.Digest);
        Assert.Equal(rows.Length, p.Rows);
        Assert.Single(p.Sample);
        var reader = new CsvWindowReader(p);
        Assert.Equal(rows[^1], reader.Read(p.Rows, 1, (_, r) => r)[0]);
        Assert.Equal(1, reader.PageReads);
        foreach (int start in new[] { 64, 203, 1, 500, 1001, 899, 1024 })
        {
            var batch = reader.Read(start, 70, (n, row) => (n, row));
            for (int i = 0; i < batch.Length; i++)
            {
                Assert.Equal(start + i, batch[i].n);
                Assert.Equal(rows[start - 1 + i], batch[i].row);
            }
        }
        int reads = reader.PageReads;
        reader.Read(1024, 70, (_, r) => r[0]);
        Assert.Equal(reads, reader.PageReads);
        Assert.Single(Directory.GetFiles(Folder));
    }

    [Theory]
    [InlineData("a", 0)]
    [InlineData("a\r\n", 0)]
    [InlineData("a\n\n", 1)]
    [InlineData("a\r\r", 1)]
    [InlineData("a\r\n\r\n\n\r\n\"\"", 4)]
    public void EmptyRecordsAndFinalTerminators(string raw, int count)
    {
        File.WriteAllText(Source, raw);
        var p = CsvService.Inspect(Source);
        Assert.Equal(count, p.Rows);
        var reader = new CsvWindowReader(p);
        Assert.All(reader.Read(1, count, (_, r) => r[0]), value => Assert.Empty(value));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.Read(0, 1, (_, r) => r));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.Read(long.MaxValue, 2, (_, r) => r));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.Read(1, count + 1, (_, r) => r));
    }

    [Fact]
    public void BufferSplitCrLfAndEmbeddedBom()
    {
        // Put CR on the final byte of the scan buffer and a literal BOM at a new page.
        var prefix = "h\n" + string.Concat(Enumerable.Repeat("x\n", 63));
        string large = new('a', 65535 - prefix.Length - 3);
        File.WriteAllText(Source, prefix + large + "\r\n\uFEFFtext\r\n\"🐈\"\"猫\"\r", new UTF8Encoding(true));
        var p = CsvService.Inspect(Source);
        var reader = new CsvWindowReader(p);
        Assert.Equal([large, "\uFEFFtext", "🐈\"猫"], reader.Read(64, 3, (_, r) => r[0]));
        Assert.Equal(65537, p.Index!.Pages[1].Offset);
    }

    [Fact]
    public void WideRowsEvictPagesAndNeverNeedAnExportOrAnIndexFile()
    {
        var headers = string.Join(',', Enumerable.Range(1, Layout.MaxColumns));
        using (var writer = File.CreateText(Source))
        {
            writer.WriteLine(headers);
            for (int i = 0; i < 1_000; i++) writer.WriteLine(headers);
        }
        var p = CsvService.Inspect(Source, sampleSize: 1);
        var reader = new CsvWindowReader(p);
        Assert.All(reader.Read(1, 1_000, (_, r) => r[^1], firstColumn: Layout.MaxColumns - 1),
            value => Assert.Equal("2048", value));
        Assert.InRange(reader.CachedBytes, 1, CsvWindowReader.CacheBudget);
        int reads = reader.PageReads;
        Assert.Equal("1", reader.Read(1, 1, (_, r) => r[0])[0]);
        Assert.Equal(reads + 1, reader.PageReads);
        Assert.Single(Directory.GetFiles(Folder));
    }

    [Fact]
    public void LongRowsAndCanceledReadsDoNotPoisonTheNextRead()
    {
        string large = new('日', 300000);
        File.WriteAllText(Source, "x\r" + large + "\r1\r2\r3\r4");
        var p = CsvService.Inspect(Source);
        Assert.Equal(1, p.Index!.Pages[0].Rows);
        var reader = new CsvWindowReader(p);
        using var cts = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => reader.Read(1, 4, (_, r) =>
        {
            cts.Cancel();
            return r[0];
        }, cts.Token));
        Assert.Equal(["2", "3", "4"], reader.Read(3, 3, (_, r) => r[0]));
        Assert.Equal(large, reader.Read(1, 1, (_, r) => r[0])[0]);
    }

    [Fact]
    public void ReplacedFileAndChangedBytesWithPreservedTimestampAreRejected()
    {
        File.WriteAllText(Source, "a\n123\n");
        var p = CsvService.Inspect(Source);
        var time = File.GetLastWriteTimeUtc(Source);
        var reader = new CsvWindowReader(p);
        File.WriteAllText(Source, "a\n789\n");
        File.SetLastWriteTimeUtc(Source, time);
        var error = Assert.Throws<UserError>(() => reader.Read(1, 1, (_, r) => r));
        Assert.DoesNotContain("789", error.Message);
        Assert.DoesNotContain(Source, error.Message);
        File.Move(Source, FileAt("old.csv"));
        File.WriteAllText(Source, "a\n123\n");
        File.SetLastWriteTimeUtc(Source, time);
        Assert.Throws<UserError>(() => reader.Read(1, 1, (_, r) => r));
    }
}
