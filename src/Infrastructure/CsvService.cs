using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.Infrastructure;

public sealed record Preview(string Path, CsvEncoding Encoding, LineEnding FirstEnding, bool MixedEndings,
    string[] Headers, string[][] Sample, long Rows, long Bytes, string Digest)
{
    internal CsvIndex? Index { get; init; }
}

public sealed record OutputOptions(CsvEncoding Encoding = CsvEncoding.Auto, LineEnding Ending = LineEnding.Auto);
public sealed record ProgressInfo(string Stage, long Rows, int Percent);
public sealed record Result(long Rows, long FormulaCells);

public static class CsvService
{
    private const int BufferSize = 65536;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Encoding Utf8Bom = new UTF8Encoding(true, true);
    private static readonly Encoding Cp932 = CodePagesEncodingProvider.Instance.GetEncoding(
        932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    internal static Encoding GetEncoding(CsvEncoding encoding) => encoding switch
    {
        CsvEncoding.Utf8 => Utf8,
        CsvEncoding.Utf8Bom => Utf8Bom,
        CsvEncoding.Cp932 => Cp932,
        _ => throw new UserError("文字コードが不正です。")
    };

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan);

    public static Preview Inspect(string path, CsvEncoding encoding = CsvEncoding.Auto, int sampleSize = 50,
        IProgress<ProgressInfo>? progress = null, CancellationToken token = default)
    {
        if (sampleSize is < 1 or > 500) throw new UserError("重複確認のサンプル件数は 1～500 で指定してください。");
        token.ThrowIfCancellationRequested();
        using var file = Open(path);
        Span<byte> prefix = stackalloc byte[4];
        prefix = prefix[..file.Read(prefix)];
        if (prefix.StartsWith(new byte[] { 0xff, 0xfe }) || prefix.StartsWith(new byte[] { 0xfe, 0xff })
            || prefix.StartsWith(new byte[] { 0, 0, 0xfe, 0xff }))
            throw new UserError("UTF-16・UTF-32 は対象外です。UTF-8 または CP932 (Shift_JIS) に変換してください。");
        var bom = prefix.StartsWith(Utf8Bom.Preamble);
        if (bom && encoding == CsvEncoding.Cp932)
            throw new UserError("UTF-8 の BOM を検出しました。UTF-8 を選択してください。");
        try
        {
            try
            {
                var detected = bom ? CsvEncoding.Utf8Bom : encoding == CsvEncoding.Cp932 ? encoding : CsvEncoding.Utf8;
                return Scan(file, detected, sampleSize, progress, token);
            }
            catch (DecoderFallbackException) when (encoding == CsvEncoding.Auto && !bom)
            {
                return Scan(file, CsvEncoding.Cp932, sampleSize, progress, token);
            }
        }
        catch (DecoderFallbackException)
        {
            throw new UserError("読み取れない文字があります。入力文字コードとファイルの内容を確認してください。");
        }
    }

    private static Preview Scan(FileStream file, CsvEncoding encoding, int sampleSize,
        IProgress<ProgressInfo>? progress, CancellationToken token)
    {
        file.Position = 0;
        using var indexing = new IndexingStream(file);
        using var text = new StreamReader(indexing, GetEncoding(encoding), false, BufferSize);
        var csv = new CsvReader(text, token);
        var headers = csv.ReadHeader();
        string first = csv.Terminator;
        bool mixed = false;
        List<string[]> sample = [];
        long rows = 0;
        int budget = 2_097_152;
        var timer = Stopwatch.StartNew();
        while (csv.Read(headers.Length) is { } row)
        {
            rows++;
            if (sample.Count < sampleSize && budget > 0)
            {
                budget -= row.Sum(v => v.Length + 16);
                if (budget >= 0 || rows == 1) sample.Add(row);
            }
            if (csv.Terminator != "" && csv.Terminator != first) mixed = true;
            Report(timer, progress, "CSV を検証中", file, rows, 0, 100);
        }
        var ending = first switch { "\r\n" => LineEnding.CrLf, "\n" => LineEnding.Lf, "\r" => LineEnding.Cr, _ => LineEnding.Auto };
        var (index, digest) = indexing.Complete(rows);
        return new(file.Name, encoding, ending, mixed, headers, sample.ToArray(), rows,
            file.Length, digest) { Index = index };
    }

    // Only compare the existing preview, one column at a time. The caller receives column
    // numbers, never inputs or converted identifiers. Repeated identical inputs are expected.
    public static int[] HmacSampleCollisions(Preview preview, IReadOnlyList<Assignment> assignments, SessionKey key,
        CancellationToken token = default)
    {
        Mapping.Validate(preview.Headers, assignments);
        var columns = new List<int>();
        for (int column = 0; column < assignments.Count; column++)
        {
            var rule = assignments[column].Rule;
            if (rule.Method != Method.HmacSha256) continue;
            var convert = rule.Compile(key);
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int row = 0; row < preview.Sample.Length; row++)
            {
                token.ThrowIfCancellationRequested();
                string input = preview.Sample[row][column];
                if (input.Length == 0) continue;
                string result = convert(input);
                if (!seen.TryAdd(result, row) && preview.Sample[seen[result]][column] != input)
                {
                    columns.Add(column + 1);
                    break;
                }
            }
        }
        return columns.ToArray();
    }

    public static Result Export(Preview preview, IReadOnlyList<Assignment> assignments, Destination destination,
        bool overwrite = false, OutputOptions? options = null, IProgress<ProgressInfo>? progress = null,
        CancellationToken token = default, SessionKey? key = null)
    {
        token.ThrowIfCancellationRequested();
        Mapping.Validate(preview.Headers, assignments);
        var converters = assignments.Select(a => a.Rule.Compile(key)).ToArray();
        options ??= new();
        var outputEncoding = GetEncoding(options.Encoding == CsvEncoding.Auto ? preview.Encoding : options.Encoding);
        var newline = options.Ending switch
        {
            LineEnding.Auto => null, LineEnding.CrLf => "\r\n", LineEnding.Lf => "\n", LineEnding.Cr => "\r",
            _ => throw new UserError("出力改行コードが不正です。")
        };
        using var file = Open(preview.Path);
        var identity = FileStamp.Get(file);
        destination.Check(overwrite, identity);
        VerifySource(file, preview, progress, token);

        file.Position = 0;
        using var text = new StreamReader(file, GetEncoding(preview.Encoding), false, BufferSize);
        var csv = new CsvReader(text, token);
        var headers = csv.ReadHeader();
        if (!headers.SequenceEqual(preview.Headers, StringComparer.Ordinal))
            throw new UserError("ヘッダーが変更されています。CSV を開き直してください。");

        long rows = 0, formulas = 0;
        var timer = Stopwatch.StartNew();
        destination.Write(stream =>
        {
            using var writer = new StreamWriter(stream, outputEncoding, BufferSize, leaveOpen: true);
            WriteRecord(headers);
            while (csv.Read(headers.Length) is { } row)
            {
                rows++;
                int length = 0;
                for (int i = 0; i < row.Length; i++)
                {
                    try
                    {
                        row[i] = converters[i](row[i]);
                        length += row[i].Length;
                        if (row[i].Length > CsvReader.FieldLimit || length > CsvReader.RecordLimit)
                            throw new UserError("変換結果が長さの上限を超えています。");
                    }
                    catch (UserError ex)
                    {
                        throw new UserError($"{rows + 1:N0} レコード目（ヘッダー含む）、{i + 1} 列目：{ex.Message}");
                    }
                }
                WriteRecord(row);
                Report(timer, progress, "マスキング中", file, rows, 20, 80);
            }
            if (rows != preview.Rows) throw new UserError("データ件数が変わりました。CSV を開き直してください。");

            void WriteRecord(string[] values)
            {
                for (int i = 0; i < values.Length; i++)
                {
                    string value = values[i];
                    if (outputEncoding == Cp932)
                    {
                        try { Cp932.GetByteCount(value); }
                        catch (EncoderFallbackException)
                        {
                            throw new UserError($"{rows + 1:N0} レコード目（ヘッダー含む）、{i + 1} 列目に CP932 (Shift_JIS) で表せない文字があります。UTF-8 を選択してください。");
                        }
                    }
                    if (LooksLikeFormula(value)) formulas++;
                    if (i > 0) writer.Write(',');
                    // Quoting prevents a literal leading U+FEFF in the first header becoming a file BOM.
                    if (value.Length == 0 || (rows == 0 && i == 0 && value[0] == '\uFEFF') ||
                        value.AsSpan().IndexOfAny(",\"\r\n") >= 0)
                    {
                        writer.Write('"');
                        writer.Write(value.Replace("\"", "\"\""));
                        writer.Write('"');
                    }
                    else writer.Write(value);
                }
                if (csv.Terminator != "") writer.Write(newline ?? csv.Terminator);
            }
        }, overwrite, token, identity);
        return new Result(rows, formulas);
    }

    public static bool LooksLikeFormula(string value)
    {
        var span = value.AsSpan().TrimStart();
        return span.Length > 0 && span[0] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠';
    }

    // The same read-only handle stays open without write/delete sharing until output is committed.
    private static void VerifySource(FileStream file, Preview preview, IProgress<ProgressInfo>? progress,
        CancellationToken token)
    {
        const string changed = "読み込み後に元の CSV が変更されました。CSV を開き直してください。";
        if (file.Length != preview.Bytes) throw new UserError(changed);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[BufferSize];
        var timer = Stopwatch.StartNew();
        int read;
        while ((read = file.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
            Report(timer, progress, "元の CSV を再確認中", file, 0, 0, 20);
        }
        if (Convert.ToHexString(hash.GetHashAndReset()) != preview.Digest) throw new UserError(changed);
    }

    private static void Report(Stopwatch timer, IProgress<ProgressInfo>? progress, string stage,
        FileStream file, long rows, int start, int span)
    {
        if (progress == null || (rows != 1 && timer.ElapsedMilliseconds < 100)) return;
        timer.Restart();
        int percent = (int)(span * (double)file.Position / Math.Max(1, file.Length));
        progress.Report(new(stage, rows, start + Math.Min(percent, span - 1)));
    }
}
