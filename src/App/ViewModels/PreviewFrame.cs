using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.App;

internal enum PreviewMode { Fields, Original, Masked, Compare }

internal sealed record PreviewLine(string[]? Original, string[]? Masked);

// Only display strings for the viewport and a small look-ahead leave the I/O worker.
// A frame is discarded on a tab, rule, key or file change.
internal sealed record PreviewFrame(long First, int Left, int Width, PreviewLine[] Rows)
{
    public bool Covers(PreviewPosition view) => First <= view.First && First + Rows.Length > view.Last &&
        Left <= view.StartColumn && Left + Width > view.EndColumn;

    public string? Value(long row, int column, bool masked)
    {
        long index = row - First;
        int cell = column - Left;
        if (index < 0 || index >= Rows.Length || cell < 0 || cell >= Width) return null;
        return (masked ? Rows[index].Masked : Rows[index].Original)?[cell];
    }

    public static PreviewFrame Read(CsvWindowReader reader, FieldView[] fields, PreviewMode mode, long first,
        int count, int left, int width, PreviewFrame? previous, CancellationToken token)
    {
        int[] columns = new int[width];
        for (int i = 0; i < width; i++) columns[i] = fields[left + i].Number - 1;
        var rows = reader.ReadColumns(first, count, columns, (number, values) =>
        {
            string[]? before = mode == PreviewMode.Masked ? null : new string[width];
            string[]? after = mode == PreviewMode.Original ? null : new string[width];
            for (int i = 0; i < width; i++)
            {
                token.ThrowIfCancellationRequested();
                int column = left + i;
                if (before != null) before[i] = previous?.Value(number, column, false) ?? Labels.Cell(values[i]);
                if (after != null) after[i] = previous?.Value(number, column, true) ?? fields[column].Transform(values[i]);
            }
            return new PreviewLine(before, after);
        }, token);
        return new(first, left, width, rows);
    }
}
