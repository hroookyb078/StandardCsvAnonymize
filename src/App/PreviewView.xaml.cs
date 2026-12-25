using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.App;

public partial class PreviewView : UserControl
{
    internal PreviewPosition Position { get; } = new();
    internal bool Loading => _queued || _pending != null;
    private StorageAccess _storage = null!;
    private Preview? _data;
    private CsvWindowReader? _reader;
    private FieldView[] _allFields = [];
    private FieldView[] _fields = [];
    private PreviewMode _mode;
    private PreviewFrame? _frame;
    private CancellationTokenSource? _pending;
    private bool _queued, _adjusting, _draft, _failed;
    private int[] _matches = [];
    private int _match = -1;
    private string? _warning;

    public PreviewView()
    {
        InitializeComponent();
        FilterBar.Changed += FilterColumns;
        foreach (var table in new[] { Table, Bottom })
        {
            table.Selected += (row, column) =>
            {
                if (row == 0 && column < 0) return;
                Position.Select(row == 0 ? ActiveRow : row, column < 0 ? ActiveColumn : column);
                Schedule();
            };
            table.Resized += (column, delta) =>
            {
                Position.ResizeColumn(column, Position.Width(column) + delta);
                Schedule();
            };
            table.ResetWidth += column =>
            {
                Position.ResizeColumn(column, PreviewPosition.DefaultWidth);
                Schedule();
            };
        }
    }

    internal void ShowDocument(Workspace? workspace, PreviewMode mode, StorageAccess storage, bool draft)
    {
        Cancel();
        var data = workspace?.Data;
        _storage = storage;
        _mode = mode;
        _allFields = workspace?.Fields ?? [];
        _draft = draft;
        _failed = false;
        _warning = null;
        _frame = null;
        Notice.Visibility = Visibility.Collapsed;
        Table.Clear();
        Bottom.Clear();
        if (!ReferenceEquals(_data, data))
        {
            _wheelRemainder = 0;
            _data = data;
            _reader = workspace?.Reader;
            FilterBar.Reset(notify: false);
            Position.Reset(data?.Rows ?? 0, _allFields.Length);
            _fields = _allFields;
            HeaderInput.Clear();
            RowInput.Clear();
            _matches = [];
            _match = -1;
            UpdateSearch();
        }
        if (mode == PreviewMode.Fields || data == null) return;
        bool compare = mode == PreviewMode.Compare;
        UpperLabel.Visibility = LowerPanel.Visibility = compare ? Visibility.Visible : Visibility.Collapsed;
        LowerRow.Height = compare ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        AutomationProperties.SetName(Table, mode == PreviewMode.Masked ? "変換後の表" : "元データの表");
        ProjectColumns();
    }

    // The folder pane can leave only 704 DIPs for the document. Shorten
    // navigation labels at that width without taking a row from either table.
    private void FitToolbar(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        bool compact = e.NewSize.Width < 825;
        RowLabel.Text = compact ? "行" : "行番号";
        RowInput.Width = compact ? 76 : 105;
        SearchLabel.Text = compact ? "列" : "列を検索";
        Previous.Content = compact ? "前" : "前へ";
        Next.Content = compact ? "次" : "次へ";
        Previous.Padding = Next.Padding = new Thickness(compact ? 6 : 10, 3, compact ? 6 : 10, 3);
        FilterLabel.Visibility = e.NewSize.Width < 930 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void FilterColumns()
    {
        Cancel();
        _frame = null;
        _warning = null;
        _failed = false;
        Notice.Visibility = Visibility.Collapsed;
        Table.Clear();
        Bottom.Clear();
        ProjectColumns();
    }

    private void ProjectColumns()
    {
        var filter = FilterBar.Value;
        var visible = filter == default ? _allFields : _allFields.Where(filter.Matches).ToArray();
        bool changed = !_fields.Select(f => f.Number).SequenceEqual(visible.Select(f => f.Number));
        _fields = visible;
        Position.Project(visible.Select(f => f.Number - 1).ToArray());
        if (changed) SearchHeaders();
        RowInput.IsEnabled = Go.IsEnabled = Position.Total > 0 && visible.Length != 0;
        ColumnCount.Text = filter == default ? "" :
            $"{visible.Length:N0} / {_allFields.Length:N0} 列を表示　出力対象は全列です";
        Schedule();
    }

    private void Cancel()
    {
        _pending?.Cancel();
        _pending = null;
    }

    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible) Schedule();
        else Cancel();
    }

    private void TableSizeChanged(object sender, SizeChangedEventArgs e) => Schedule();

    private void Schedule()
    {
        if (_queued || !IsVisible || _data == null || _mode == PreviewMode.Fields) return;
        // Coalesce resize, wheel and thumb events. A late network read cannot
        // update a different viewport, tab, rule set, or document.
        _queued = true;
        Dispatcher.InvokeAsync(Refresh, DispatcherPriority.Background);
    }

    private void UpdateBars()
    {
        if (!RowInput.IsKeyboardFocused && _warning == null)
            RowInput.Text = Position.Total == 0 ? "" : ActiveRow.ToString(CultureInfo.InvariantCulture);
        if (_match >= 0 && _matches[_match] != Position.Column)
        {
            _match = -1;
            UpdateSearch();
        }
        _adjusting = true;
        try
        {
            Vertical.Maximum = Position.MaxTop - 1;
            Vertical.ViewportSize = Vertical.LargeChange = Position.Capacity;
            Vertical.Value = Position.First - 1;
            Vertical.IsEnabled = Position.Columns > 0 && Vertical.Maximum > 0;
            Horizontal.Maximum = Position.MaxLeft;
            Horizontal.ViewportSize = Horizontal.LargeChange = Position.ViewWidth;
            Horizontal.Value = Position.Left;
            Horizontal.IsEnabled = Horizontal.Maximum > 0;
        }
        finally { _adjusting = false; }
    }

    private void Draw()
    {
        string rows = Position.Total == 0 ? "0 行" : $"{Position.First:N0}～{Position.Last:N0} / {Position.Total:N0} 行";
        Range.Text = Position.Columns == 0 ? "表示列なし" :
            $"{rows}　　{Position.StartColumn + 1:N0}～{Position.EndColumn + 1:N0} / {Position.Columns:N0} 列";
        Table.Draw(Position, _fields, _frame, _mode == PreviewMode.Masked);
        if (_mode == PreviewMode.Compare) Bottom.Draw(Position, _fields, _frame, true);
    }

    private void UpdateMessage()
    {
        var loading = _pending != null;
        Message.Foreground = (System.Windows.Media.Brush)FindResource(_warning != null || _draft ? "Alert" : "Muted");
        Message.Text = _warning ?? (loading ? "読み込み中…" : _draft ? "編集中の内容は反映前です。" :
            _mode == PreviewMode.Original ? "Shift＋ホイールで横移動　↵ 改行　⇥ タブ　長い値は省略" :
            "未設定は「—」　承認待ちは候補で変換　長い値は省略");
    }

    private async void Refresh()
    {
        _queued = false;
        if (!IsVisible || _data == null || _reader == null || _mode == PreviewMode.Fields) return;
        double height = _mode == PreviewMode.Compare ? Math.Min(Table.ActualHeight, Bottom.ActualHeight) : Table.ActualHeight;
        if (Table.ActualWidth <= 0 || height <= 0) return;
        Position.Resize(Table.ActualWidth, height);
        UpdateBars();
        Cancel();
        if (Position.Columns == 0 || Position.Total == 0)
        {
            NoticeText.Text = Position.Columns == 0 ? "条件に合う列がありません。絞り込みを解除してください。" :
                "ヘッダーのみの CSV です。データ行はありません。";
            Retry.Visibility = Visibility.Collapsed;
            Notice.Visibility = Visibility.Visible;
        }
        if (Position.Columns == 0 || Position.Total == 0 || _failed || _frame?.Covers(Position) == true)
        {
            Draw();
            UpdateMessage();
            return;
        }

        var reader = _reader;
        var mode = _mode;
        var fields = _fields;
        var previous = _frame;
        // Keep additional display rows in the direction of travel. The reader
        // also caches nearby raw records, with independent row and byte limits.
        bool back = previous != null && Position.First < previous.First;
        // Do not wait for a slow regex or a very large record outside the view.
        bool prefetch = _data.Bytes / _data.Rows < 131072 && (mode == PreviewMode.Original ||
            !fields.Any(f => f.Setting.Rule.Method == Method.RegexReplace));
        long first = prefetch ? Math.Max(1, Position.First - (back ? 12 : 3)) : Position.First;
        long last = prefetch ? Math.Min(Position.Total, Position.Last + (back ? 3 : 12)) : Position.Last;
        int count = (int)(last - first + 1);
        int left = prefetch ? Math.Max(0, Position.StartColumn - 1) : Position.StartColumn;
        int width = Math.Min(Position.Columns, Position.EndColumn + (prefetch ? 2 : 1)) - left;
        using var request = new CancellationTokenSource();
        _pending = request;
        try
        {
            var read = _storage.ReadAsync(_data.Path,
                token => PreviewFrame.Read(reader, fields, mode, first, count, left, width, previous, token), request.Token);
            // Avoid a second layout and a flash of empty cells on quick reads.
            // Show the target range and placeholders only for slower requests.
            if (await Task.WhenAny(read, Task.Delay(100, request.Token)) != read && _pending == request && !_queued)
            {
                Draw();
                UpdateMessage();
            }
            var frame = await read;
            if (_pending != request || _queued) return;
            _frame = frame;
            Draw();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (_pending != request || _queued) return;
            _failed = true;
            _frame = null;
            Draw();
            NoticeText.Text = MainWindow.Explain(ex);
            Retry.Visibility = Notice.Visibility = Visibility.Visible;
        }
        finally
        {
            if (_pending == request)
            {
                _pending = null;
                UpdateMessage();
            }
        }
    }

    private void RetryRead(object sender, RoutedEventArgs e)
    {
        _failed = false;
        Notice.Visibility = Visibility.Collapsed;
        Schedule();
    }

    private void Scrolled(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_adjusting || _data == null) return;
        Move((long)Math.Round(Vertical.Value) + 1, Horizontal.Value);
    }

    private void Move(long row, double left)
    {
        _warning = null;
        Position.Scroll(row, left);
        Schedule();
    }

    internal bool ScrollAcross(int delta)
    {
        if (Position.MaxLeft == 0 || !Tables.IsMouseOver) return false;
        Move(Position.First, Position.Left + delta * (PreviewPosition.DefaultWidth / 120));
        return true;
    }

    private double _wheelRemainder;
    private void Wheel(object sender, MouseWheelEventArgs e)
    {
        if (Position.Columns == 0) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = ScrollAcross(-e.Delta);
            return;
        }
        int lines = SystemParameters.WheelScrollLines;
        _wheelRemainder += (lines < 0 ? Position.Capacity : lines) * e.Delta / 120.0;
        int delta = (int)_wheelRemainder;
        _wheelRemainder -= delta;
        if (delta != 0) Move(Position.First - delta, Position.Left);
        e.Handled = true;
    }

    private long ActiveRow => Math.Clamp(Position.Row, Position.First, Math.Max(1, Position.Last));
    private int ActiveColumn => Position.Column >= Position.StartColumn && Position.Column <= Position.EndColumn
        ? Position.Column : Math.Min(Position.EndColumn, Position.StartColumn +
            (Position.X(Position.StartColumn) < Position.Gutter ? 1 : 0));

    private void GoToRow(object sender, RoutedEventArgs e)
    {
        if (!long.TryParse(RowInput.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long row) ||
            row < 1 || row > Position.Total)
        {
            _warning = $"1～{Position.Total:N0} の行番号を入力してください。";
            UpdateMessage();
            RowInput.Focus();
            RowInput.SelectAll();
            return;
        }
        _warning = null;
        Position.Select(row, ActiveColumn, alignRow: true);
        Table.Focus();
        Schedule();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => SearchHeaders();

    private void SearchHeaders()
    {
        string query = HeaderInput.Text;
        _matches = query.Length == 0 ? [] : Enumerable.Range(0, _fields.Length)
            .Where(i => _fields[i].Setting.Header.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        _match = -1;
        UpdateSearch();
    }

    private void UpdateSearch()
    {
        Next.IsEnabled = Previous.IsEnabled = _matches.Length > 0;
        SearchResult.Visibility = HeaderInput.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Matches.Text = HeaderInput.Text.Length == 0 ? "" : _matches.Length == 0 ? "該当なし" :
            _match < 0 ? $"{_matches.Length:N0} 件" : $"{_match + 1:N0} / {_matches.Length:N0}";
    }

    private void FindHeader(object sender, RoutedEventArgs e)
    {
        if (_matches.Length == 0) return;
        _warning = null;
        bool back = sender == Previous;
        _match = _match < 0 ? back ? _matches.Length - 1 : 0 :
            (_match + (back ? -1 : 1) + _matches.Length) % _matches.Length;
        Position.Select(ActiveRow, _matches[_match], alignColumn: true);
        UpdateSearch();
        Schedule();
    }

    internal bool Shortcut(Key key)
    {
        switch (key)
        {
            case Key.G when RowInput.IsEnabled: RowInput.Focus(); RowInput.SelectAll(); return true;
            case Key.F: HeaderInput.Focus(); HeaderInput.SelectAll(); return true;
            case Key.Home: Position.Select(1, 0); break;
            case Key.End: Position.Select(Position.Total, Position.Columns - 1); break;
            default: return false;
        }
        _warning = null;
        Table.Focus();
        Schedule();
        return true;
    }

    private void Navigate(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && RowInput.IsKeyboardFocused)
        {
            e.Handled = true;
            GoToRow(Go, e);
            return;
        }
        if (e.Key == Key.Enter && HeaderInput.IsKeyboardFocused)
        {
            e.Handled = true;
            FindHeader(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? Previous : Next, e);
            return;
        }
        if (!Tables.IsKeyboardFocusWithin || Keyboard.Modifiers != ModifierKeys.None || Position.Columns == 0) return;
        long row = ActiveRow;
        int column = ActiveColumn;
        switch (e.Key)
        {
            case Key.Up: row--; break;
            case Key.Down: row++; break;
            case Key.Left: column--; break;
            case Key.Right: column++; break;
            case Key.Home: column = 0; break;
            case Key.End: column = Position.Columns - 1; break;
            case Key.PageUp: row -= Position.Capacity; break;
            case Key.PageDown: row += Position.Capacity; break;
            default: return;
        }
        e.Handled = true;
        _warning = null;
        Position.Select(row, column);
        Schedule();
    }
}
