using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation.Peers;

namespace StandardCsvAnonymize.App;

// Reuse just the cells on screen. Neither a row collection nor one WPF column
// per input header is created. Both tables are driven by the same position.
public sealed class PreviewTable : Canvas
{
    private readonly List<Cell> _cells = [];
    private readonly List<Thumb> _grips = [];
    private int _used;
    private sealed class Cell
    {
        public readonly TextBlock Text = new()
        {
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap, Margin = new Thickness(8, 0, 8, 0)
        };
        public readonly Border Box = new() { BorderThickness = new Thickness(0, 0, 1, 1) };
        public long Row;
        public int Column;
        public (bool Header, bool Gutter, bool Highlight, bool Active)? Style;
    }

    internal event Action<long, int>? Selected;
    internal event Action<int, double>? Resized;
    internal event Action<int>? ResetWidth;
    internal string? Displayed(long row, int column) =>
        _cells.FirstOrDefault(c => c.Box.IsVisible && c.Row == row && c.Column == column)?.Text.Text;

    public PreviewTable()
    {
        ClipToBounds = true;
        Focusable = true;
        Background = Brushes.White;
        SnapsToDevicePixels = true;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    internal void Clear()
    {
        Children.Clear();
        _cells.Clear();
        _grips.Clear();
        _used = 0;
    }

    private Cell NextCell()
    {
        if (_used == _cells.Count)
        {
            var cell = new Cell();
            cell.Box.Child = cell.Text;
            cell.Box.MouseLeftButtonDown += (_, e) =>
            {
                Focus();
                Selected?.Invoke(cell.Row, cell.Column);
                e.Handled = true;
            };
            _cells.Add(cell);
            Children.Add(cell.Box);
        }
        return _cells[_used++];
    }

    private void Grip(int slot, int column, double right)
    {
        if (slot == _grips.Count)
        {
            var thumb = new Thumb
            {
                Width = 8, Height = PreviewPosition.HeaderHeight, Cursor = Cursors.SizeWE,
                Opacity = 0, Focusable = false, IsTabStop = false, ToolTip = "ドラッグで幅を変更・ダブルクリックで元に戻す"
            };
            thumb.DragDelta += (_, e) => Resized?.Invoke((int)thumb.Tag, e.HorizontalChange);
            thumb.MouseDoubleClick += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Left) ResetWidth?.Invoke((int)thumb.Tag);
                e.Handled = true;
            };
            SetZIndex(thumb, 1);
            Children.Add(thumb);
            _grips.Add(thumb);
        }
        var grip = _grips[slot];
        grip.Tag = column;
        grip.Visibility = Visibility.Visible;
        SetLeft(grip, right - 4);
    }

    internal void Draw(PreviewPosition view, FieldView[] fields, PreviewFrame? frame, bool masked)
    {
        _used = 0;
        var line = (Brush)FindResource("Outline");
        var ink = (Brush)FindResource("Ink");
        var muted = (Brush)FindResource("Muted");
        var accent = (Brush)FindResource("Accent");
        var mint = (Brush)FindResource("Mint");
        var header = (Brush)FindResource("Canvas");
        int grip = 0;
        for (int c = view.StartColumn; c <= view.EndColumn; c++)
        {
            double x = view.X(c), width = view.Width(c);
            Place(0, c, x, width, $"{fields[c].Number}. {fields[c].Header}");
            Grip(grip++, c, x + width);
            for (long row = view.First; row <= view.Last; row++)
                Place(row, c, x, width, frame?.Value(row, c, masked) ?? "…");
        }

        Place(0, -1, 0, view.Gutter, "行");
        for (long row = view.First; row <= view.Last; row++)
            Place(row, -1, 0, view.Gutter, row.ToString("N0"));

        for (int i = grip; i < _grips.Count; i++) _grips[i].Visibility = Visibility.Collapsed;
        for (int i = _used; i < _cells.Count; i++)
        {
            var cell = _cells[i];
            if (cell.Box.Visibility == Visibility.Collapsed) break;
            cell.Box.Visibility = Visibility.Collapsed;
            cell.Text.Text = "";
            cell.Box.ToolTip = null;
        }

        void Place(long row, int column, double x, double width, string value)
        {
            var cell = NextCell();
            cell.Row = row;
            cell.Column = column;
            bool label = row == 0 || column < 0;
            bool current = row == view.Row && column == view.Column;
            bool highlight = current || (label && (row == view.Row || column == view.Column));
            var box = cell.Box;
            var text = cell.Text;
            if (box.Visibility != Visibility.Visible) box.Visibility = Visibility.Visible;
            if (box.Width != width) box.Width = width;
            double y = row == 0 ? 0 : PreviewPosition.HeaderHeight + (row - view.First) * PreviewPosition.RowHeight;
            if (GetLeft(box) != x) SetLeft(box, x);
            if (GetTop(box) != y) SetTop(box, y);
            if (text.Text != value)
            {
                box.ToolTip = value;
                text.Text = value;
            }
            // Normal scrolling changes only text. Avoid invalidating measure,
            // tab order and styles on every cell for each wheel event.
            var style = (row == 0, column < 0, highlight, current);
            if (cell.Style == style) return;
            cell.Style = style;
            box.Height = row == 0 ? PreviewPosition.HeaderHeight : PreviewPosition.RowHeight;
            box.Background = highlight ? mint : label ? header : Brushes.White;
            box.BorderBrush = current ? accent : line;
            box.BorderThickness = current ? new Thickness(1.5) : new Thickness(0, 0, 1, 1);
            SetZIndex(box, column < 0 ? 2 : 0);
            text.Foreground = highlight ? accent : label ? muted : ink;
            text.FontSize = label ? 12 : 13;
            text.FontWeight = row == 0 || highlight ? FontWeights.SemiBold : FontWeights.Normal;
            text.TextAlignment = column < 0 ? TextAlignment.Right : TextAlignment.Left;
        }
    }
}
