using System.Security.Cryptography;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.Infrastructure;

// Starts are byte offsets in the original file, never character or physical line counts.
internal sealed record CsvIndex(FileStamp Stamp, CsvPage[] Pages)
{
    public int Locate(long row)
    {
        int lo = 0, hi = Pages.Length;
        while (lo + 1 < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (Pages[mid].First <= row) lo = mid;
            else hi = mid;
        }
        return lo;
    }
}

internal readonly record struct CsvPage(long First, long Offset, int Rows, int Length, byte[] Digest);

// Observe exactly the bytes already read for validation. A StreamReader can read ahead,
// and re-encoding decoded CP932 characters does not reliably reproduce source offsets.
internal sealed class IndexingStream(FileStream source) : Stream
{
    internal const int PageRows = 64;
    private const int TargetBytes = 256 * 1024;
    private readonly List<CsvPage> _pages = [];
    private readonly IncrementalHash _fileHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly IncrementalHash _pageHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long _position, _start, _rows;
    private int _count;
    private bool _quoted, _afterCr, _nextRecord;

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int length = source.Read(buffer);
        if (length > 0) Index(buffer[..length]);
        return length;
    }

    private void Index(ReadOnlySpan<byte> bytes)
    {
        // Quotes and newlines are single bytes and cannot be continuation bytes
        // in UTF-8 or CP932. Escaped quotes toggle twice. CsvReader still validates
        // syntax, column counts and limits, including inside multi-line fields.
        _fileHash.AppendData(bytes);
        int cursor = 0, segment = 0;
        while (cursor < bytes.Length)
        {
            if (_nextRecord)
            {
                if (_afterCr && bytes[cursor] == '\n')
                {
                    _afterCr = false;
                    if (++cursor == bytes.Length) break;
                }
                _nextRecord = false;
                long offset = _position + cursor;
                if (_count == 0 || _count == PageRows || offset - _start >= TargetBytes)
                {
                    if (_count != 0)
                    {
                        _pageHash.AppendData(bytes[segment..cursor]);
                        FinishPage(offset);
                    }
                    // The first such offset skips the header (and any BOM).
                    _start = offset;
                    segment = cursor;
                }
                _rows++;
                _count++;
            }
            int skip = bytes[cursor..].IndexOfAny((byte)'"', (byte)'\r', (byte)'\n');
            if (skip < 0) break;
            cursor += skip;
            byte ch = bytes[cursor++];
            if (ch == '"') _quoted = !_quoted;
            else if (!_quoted)
            {
                _nextRecord = true;
                _afterCr = ch == '\r';
            }
        }
        if (_count != 0) _pageHash.AppendData(bytes[segment..]);
        _position += bytes.Length;
    }

    private void FinishPage(long end)
    {
        _pages.Add(new(_rows - _count + 1, _start, _count, checked((int)(end - _start)), _pageHash.GetHashAndReset()));
        _count = 0;
    }

    public (CsvIndex Index, string Digest) Complete(long rows)
    {
        if (_count > 0) FinishPage(_position);
        var stamp = FileStamp.Get(source);
        if (rows != _rows || _position != stamp.Size)
            throw new UserError("CSV の行位置を確認できませんでした。ファイルを開き直してください。");
        return (new(stamp, _pages.ToArray()), Convert.ToHexString(_fileHash.GetHashAndReset()));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _pageHash.Dispose();
            _fileHash.Dispose();
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => _position; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
