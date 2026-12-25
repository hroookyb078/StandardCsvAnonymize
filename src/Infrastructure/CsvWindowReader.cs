using System.Security.Cryptography;
using System.Text;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.Infrastructure;

/// <summary>One bounded, memory-only page cache per open CSV, shared by both preview panes.</summary>
public sealed class CsvWindowReader(Preview preview)
{
    private const string Changed = "読み込み後に元の CSV が変更されました。再読込してください。";
    internal const long CacheBudget = 12 * 1024 * 1024;
    private const int MaxPages = 16;
    private sealed record Page(int Number, byte[] Bytes, int[] Starts)
    {
        public long Size => 128L + Bytes.Length + Starts.Length * sizeof(int);

        public string[] Cells(Encoding encoding, int first, int count, int[]? columns)
        {
            var result = new string[count];
            for (int i = 0; i < count; i++)
            {
                int index = first + (columns == null ? i : columns[i]);
                var field = Bytes.AsSpan(Starts[index], Starts[index + 1] - Starts[index]);
                if (!field.IsEmpty && field[^1] is (byte)',' or (byte)'\r' or (byte)'\n')
                {
                    field = field[..^1];
                    if (!field.IsEmpty && field[^1] == '\r') field = field[..^1];
                }
                bool quoted = !field.IsEmpty && field[0] == '"';
                result[i] = quoted ? encoding.GetString(field[1..^1]).Replace("\"\"", "\"") : encoding.GetString(field);
            }
            return result;
        }
    }
    private readonly LinkedList<Page> _pages = [];
    private readonly CsvIndex _index = preview.Index ?? throw new ArgumentException("CSV の行位置がありません。", nameof(preview));
    private readonly SemaphoreSlim _gate = new(1, 1);
    internal long CachedBytes { get; private set; }
    internal int PageReads { get; private set; }

    // Only projected cells leave the worker. Releasing the file between requests
    // keeps the source replaceable and avoids retaining SMB handles in the UI.
    public T[] Read<T>(long first, int count, Func<long, string[], T> project, CancellationToken token = default,
        int firstColumn = 0, int? columnCount = null) =>
        ReadCore(first, count, project, token, firstColumn, columnCount ?? preview.Headers.Length - firstColumn, null);

    // Project the viewport directly from cached offsets. A sparse selection such as
    // columns 1 and 2048 does not decode, retain or transform the columns between them.
    public T[] ReadColumns<T>(long first, int count, IReadOnlyList<int> columns,
        Func<long, string[], T> project, CancellationToken token = default)
    {
        var selected = columns.ToArray();
        if (selected.Length == 0 || selected.Length > preview.Headers.Length ||
            selected.Any(i => (uint)i >= (uint)preview.Headers.Length))
            throw new ArgumentOutOfRangeException(nameof(columns));
        return ReadCore(first, count, project, token, 0, selected.Length, selected);
    }

    private T[] ReadCore<T>(long first, int count, Func<long, string[], T> project, CancellationToken token,
        int firstColumn, int width, int[]? columns)
    {
        if (first < 1 || count < 0 || first - 1 > preview.Rows - count)
            throw new ArgumentOutOfRangeException(nameof(first));
        if (firstColumn < 0 || width < 1 || firstColumn > preview.Headers.Length - width)
            throw new ArgumentOutOfRangeException(nameof(firstColumn));
        token.ThrowIfCancellationRequested();
        if (count == 0) return [];
        // A canceled remote request can still be unwinding on its worker thread.
        _gate.Wait(token);
        try
        {
            using var file = new FileStream(preview.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.RandomAccess);
            if (FileStamp.Get(file) != _index.Stamp) throw new UserError(Changed);
            var encoding = CsvService.GetEncoding(preview.Encoding);
            var result = new T[count];
            int number = _index.Locate(first);
            for (int i = 0; i < count; number++)
            {
                token.ThrowIfCancellationRequested();
                var page = GetPage(file, number, token);
                int offset = (int)(first + i - _index.Pages[number].First);
                while (offset < _index.Pages[number].Rows && i < count)
                {
                    token.ThrowIfCancellationRequested();
                    var values = page.Cells(encoding, offset * preview.Headers.Length + firstColumn, width, columns);
                    result[i] = project(first + i, values);
                    offset++;
                    i++;
                }
            }
            return result;
        }
        finally { _gate.Release(); }
    }

    private Page GetPage(FileStream file, int number, CancellationToken token)
    {
        for (var node = _pages.First; node != null; node = node.Next)
        {
            if (node.Value.Number != number) continue;
            _pages.Remove(node);
            _pages.AddFirst(node);
            return node.Value;
        }

        var page = _index.Pages[number];
        file.Position = page.Offset;
        var bytes = new byte[page.Length];
        file.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(page.Digest)) throw new UserError(Changed);
        PageReads++;
        var loaded = new Page(number, bytes, FieldStarts(bytes, page.Rows * preview.Headers.Length, token));
        long size = loaded.Size;

        while (_pages.Last is { } last && (_pages.Count >= MaxPages || CachedBytes + size > CacheBudget))
        {
            CachedBytes -= last.Value.Size;
            _pages.RemoveLast();
        }
        if (size <= CacheBudget)
        {
            _pages.AddFirst(loaded);
            CachedBytes += size;
        }
        return loaded;
    }

    // The digest proves these exact bytes passed CsvReader. Keep offsets rather
    // than thousands of strings for columns outside the horizontal viewport.
    // An ASCII separator cannot appear inside a UTF-8 or CP932 multibyte sequence.
    private static int[] FieldStarts(byte[] bytes, int cells, CancellationToken token)
    {
        var starts = new int[cells + 1];
        bool quoted = false;
        int found = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            if ((i & 8191) == 0) token.ThrowIfCancellationRequested();
            byte ch = bytes[i];
            if (ch == '"') quoted = !quoted;
            if (quoted || ch is not ((byte)',' or (byte)'\r' or (byte)'\n')) continue;
            if (ch == '\r' && i + 1 < bytes.Length && bytes[i + 1] == '\n') i++;
            if (++found > cells) throw new UserError(Changed);
            starts[found] = i + 1;
        }
        if (found == cells - 1) starts[++found] = bytes.Length; // no final terminator
        if (quoted || found != cells || starts[found] != bytes.Length) throw new UserError(Changed);
        return starts;
    }
}
