namespace StandardCsvAnonymize.App;

// Row numbers are one-based Int64 values. Horizontal offsets are in WPF device-independent units.
internal sealed class PreviewPosition
{
    public const double DefaultWidth = 160;
    public const double HeaderHeight = 30;
    public const double RowHeight = 28;
    private double[] _edges = [0];
    private double[] _widths = [];
    private int[] _sources = [];
    private long _anchor = 1;
    private double _left;
    public double Gutter { get; private set; }
    public long Total { get; private set; }
    public int Columns => _edges.Length - 1;
    public int Capacity { get; private set; } = 1;
    public double ViewWidth { get; private set; }
    public long MaxTop => Math.Max(1, Total - Capacity + 1);
    public double MaxLeft => Math.Max(0, _edges[^1] - ViewWidth);
    public long First => Math.Min(_anchor, MaxTop);
    public long Last => Math.Min(Total, First + Capacity - 1);
    public double Left => Math.Min(_left, MaxLeft);
    public int StartColumn { get; private set; }
    public int EndColumn { get; private set; }
    public long Row { get; private set; } = 1;
    public int Column { get; private set; }
    public double X(int index) => _edges[index] - Left + Gutter;
    public double Width(int index) => _edges[index + 1] - _edges[index];

    public void Reset(long rows, int columns)
    {
        Total = rows;
        _widths = Enumerable.Repeat(DefaultWidth, columns).ToArray();
        _sources = Enumerable.Range(0, columns).ToArray();
        _edges = Enumerable.Range(0, columns + 1).Select(i => i * DefaultWidth).ToArray();
        Gutter = Math.Max(58, Total.ToString("N0").Length * 9 + 20);
        Row = _anchor = 1;
        Column = 0;
        _left = 0;
        FindColumns();
    }

    public void Project(int[] sources)
    {
        if (_sources.AsSpan().SequenceEqual(sources)) return;
        int active = Columns == 0 ? -1 : _sources[Column];
        _sources = sources;
        _edges = new double[sources.Length + 1];
        for (int i = 0; i < sources.Length; i++) _edges[i + 1] = _edges[i] + _widths[sources[i]];
        Column = Math.Max(Array.IndexOf(sources, active), 0);
        _left = _edges[Column];
        FindColumns();
    }

    public void Resize(double width, double height)
    {
        double available = Math.Max(1, width - Gutter);
        int capacity = Math.Max(1, (int)Math.Floor((height - HeaderHeight) / RowHeight));
        if (ViewWidth == available && Capacity == capacity) return;
        bool rowVisible = Row >= First && Row <= Last;
        bool columnVisible = Columns > 0 && Column >= StartColumn && Column <= EndColumn;
        ViewWidth = available;
        Capacity = capacity;
        if (rowVisible && Row > Last) _anchor = Row - Capacity + 1;
        if (columnVisible && _edges[Column + 1] > Left + ViewWidth && _edges[Column] >= Left)
            _left = Math.Max(_edges[Column], _edges[Column + 1] - ViewWidth);
        FindColumns();
    }

    public void ResizeColumn(int index, double width)
    {
        double delta = Math.Clamp(Math.Round(width), 72, 1200) - Width(index);
        _widths[_sources[index]] = Width(index) + delta;
        for (int i = index + 1; i < _edges.Length; i++) _edges[i] += delta;
        _left = Left;
        FindColumns();
    }

    private void FindColumns()
    {
        if (Columns == 0)
        {
            StartColumn = 0;
            EndColumn = -1;
            return;
        }
        int start = Array.BinarySearch(_edges, Left);
        StartColumn = Math.Clamp(start < 0 ? ~start - 1 : start, 0, Columns - 1);
        int end = Array.BinarySearch(_edges, Left + ViewWidth);
        EndColumn = Math.Clamp((end < 0 ? ~end : end) - 1, StartColumn, Columns - 1);
    }

    public void Scroll(long first, double left)
    {
        // Keep a logical anchor, including the last row/column, when switching
        // between a single pane and two shorter panes or resizing the window.
        _anchor = first >= MaxTop && MaxTop > 1 ? Total : Math.Clamp(first, 1, MaxTop);
        _left = left >= MaxLeft && MaxLeft > 0 ? _edges[^1] : Math.Clamp(left, 0, MaxLeft);
        FindColumns();
    }

    public void Select(long row, int column, bool alignRow = false, bool alignColumn = false)
    {
        if (Columns == 0) return;
        Row = Math.Clamp(row, 1, Math.Max(1, Total));
        Column = Math.Clamp(column, 0, Columns - 1);
        var first = alignRow || Row < First ? Row : Row > Last ? Row - Capacity + 1 : First;
        var left = Left;
        if (alignColumn || _edges[Column] < left) left = _edges[Column];
        else if (_edges[Column + 1] > left + ViewWidth)
            left = Math.Max(_edges[Column], _edges[Column + 1] - ViewWidth);
        _anchor = alignRow || Row == Total ? Row : first;
        _left = Column == Columns - 1 && Width(Column) <= ViewWidth ? _edges[^1] : left;
        FindColumns();
    }
}
