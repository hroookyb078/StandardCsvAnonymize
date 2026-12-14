using System.Text;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.Infrastructure;

// A logical record can span multiple physical lines. No trimming, type inference or recovery.
internal sealed class CsvReader(TextReader input, CancellationToken token)
{
    public const int FieldLimit = 1_048_576;
    public const int RecordLimit = 4_194_304;
    private readonly StringBuilder _field = new();
    private readonly List<string> _values = [];
    private long _record;
    private int _length;

    public string Terminator { get; private set; } = "";

    private UserError Error(string reason) =>
        new($"{_record:N0} レコード目（ヘッダー含む）、{_values.Count + 1} 列目：{reason}");

    public string[] ReadHeader()
    {
        var headers = Read() ?? throw new UserError("CSV が空です。ヘッダー行が必要です。");
        for (int i = 0; i < headers.Length; i++)
            if (!Layout.IsValidHeader(headers[i]))
                throw new UserError($"{i + 1} 列目のヘッダーが空欄、または {Layout.MaxHeaderLength:N0} 文字を超えています。");
        return headers;
    }

    public string[]? Read(int? expected = null)
    {
        token.ThrowIfCancellationRequested();
        if (input.Peek() < 0) return null;
        _record++;
        _length = 0;
        _values.Clear();
        while (true)
        {
            if (_values.Count >= Layout.MaxColumns)
                throw Error($"列数の上限は {Layout.MaxColumns:N0} です。");
            _field.Clear();
            int ch = input.Read();
            if (ch == '"')
            {
                while (true)
                {
                    ch = input.Read();
                    if (ch == -1) throw Error("引用符が閉じていません。");
                    if (ch == '"')
                    {
                        ch = input.Read();
                        if (ch != '"') break;
                    }
                    Append((char)ch);
                }
                if (ch is not (',' or '\r' or '\n' or -1))
                    throw Error("閉じ引用符の後に区切り文字以外があります。");
            }
            else
            {
                while (ch is not (',' or '\r' or '\n' or -1))
                {
                    if (ch == '"') throw Error("引用符の位置が不正です。");
                    Append((char)ch);
                    ch = input.Read();
                }
            }
            _values.Add(_field.ToString());
            if (ch == ',') continue;
            Terminator = ch switch { '\r' => "\r", '\n' => "\n", _ => "" };
            if (ch == '\r' && input.Peek() == '\n')
            {
                input.Read();
                Terminator = "\r\n";
            }
            if (expected != null && expected != _values.Count)
                throw new UserError($"{_record:N0} レコード目（ヘッダー含む）の列数は {_values.Count} です。ヘッダーは {expected} 列です。");
            return _values.ToArray();
        }
    }

    private void Append(char ch)
    {
        if (ch == '\0') throw Error("NUL を検出しました。文字コードを確認してください。");
        if (++_length > RecordLimit || _field.Length >= FieldLimit)
            throw Error("フィールドまたはレコードの長さが上限を超えています。");
        if ((_length & 8191) == 0) token.ThrowIfCancellationRequested();
        _field.Append(ch);
    }
}
