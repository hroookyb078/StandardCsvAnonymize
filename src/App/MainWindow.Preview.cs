using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace StandardCsvAnonymize.App;

public partial class MainWindow
{
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ((HwndSource)PresentationSource.FromVisual(this)).AddHook(HorizontalWheel);
    }

    private IntPtr HorizontalWheel(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int MouseHWheel = 0x020E;
        if (message == MouseHWheel && PreviewPanel.IsVisible && Shell.IsEnabled)
        {
            var grid = PreviewGrid.IsMouseOver ? PreviewGrid : ConvertedGrid.IsMouseOver ? ConvertedGrid : null;
            if (grid != null) handled = ScrollAcross(grid, (short)(wParam.ToInt64() >> 16));
        }
        return IntPtr.Zero;
    }

    private void ShowPreview()
    {
        bool edit = FieldsTab.IsChecked == true;
        bool compare = CompareTab.IsChecked == true;
        bool masked = MaskedTab.IsChecked == true;
        FieldsPanel.Visibility = Show(edit);
        PreviewPanel.Visibility = Show(!edit);
        UpperLabel.Visibility = LowerPanel.Visibility = Show(compare);
        PreviewGrid.CanUserResizeColumns = !compare;
        LowerRow.Height = compare ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        foreach (var grid in new[] { PreviewGrid, ConvertedGrid })
        {
            grid.ItemsSource = null;
            grid.Columns.Clear();
        }
        if (edit || _work.Data == null) return;
        PreviewInfo.Text = _work.SampleLabel + "　Shift＋ホイールで横移動　↵ 改行　⇥ タブ　長い値は省略" +
            (masked || compare ? "　未設定は「—」、承認待ちは候補で変換" : "") +
            (Editor.HasDraft ? "　編集中の内容は反映前です。" : "");
        FillPreview(PreviewGrid, masked);
        if (compare) FillPreview(ConvertedGrid, true);
    }

    private void FillPreview(DataGrid grid, bool masked)
    {
        var style = (Style)FindResource("CellText");
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "行", Binding = new Binding(nameof(SampleRow.Number)), Width = 56, ElementStyle = style
        });
        int offset = Math.Max(0, PreviewRange.SelectedIndex) * PreviewPageSize;
        foreach (var field in _work.Fields.Skip(offset).Take(PreviewPageSize))
        {
            int index = field.Number - 1;
            string header = $"{field.Number}. {field.Header}";
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = new TextBlock { Text = header, ToolTip = header, TextTrimming = TextTrimming.CharacterEllipsis },
                Binding = new Binding($"[{index}]") { Mode = BindingMode.OneWay },
                Width = 160, ElementStyle = style
            });
        }
        grid.ItemsSource = _work.Data!.Sample.Select((row, i) => new SampleRow(i + 1, row, _work.Fields, masked)).ToArray();
        if (grid.Items.Count > 0) grid.ScrollIntoView(grid.Items[0], grid.Columns[0]);
    }

    internal static T? Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) return found;
            if (Descendant<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private static bool ScrollAcross(DataGrid grid, int delta)
    {
        var scroll = Descendant<ScrollViewer>(grid);
        if (scroll == null || scroll.ScrollableWidth <= 0) return false;
        scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + delta * (160.0 / 120));
        return true;
    }

    private void PreviewWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            e.Handled = ScrollAcross((DataGrid)sender, -e.Delta);
    }

    private void SyncScroll(object sender, ScrollChangedEventArgs e)
    {
        if (CompareTab.IsChecked != true || e.OriginalSource is not ScrollViewer from ||
            (e.HorizontalChange == 0 && e.VerticalChange == 0)) return;
        var other = sender == PreviewGrid ? ConvertedGrid : PreviewGrid;
        if (Descendant<ScrollViewer>(other) is not { } to) return;
        if (e.HorizontalChange != 0 && Math.Abs(to.HorizontalOffset - from.HorizontalOffset) > 0.1)
            to.ScrollToHorizontalOffset(from.HorizontalOffset);
        if (e.VerticalChange != 0 && Math.Abs(to.VerticalOffset - from.VerticalOffset) > 0.1)
            to.ScrollToVerticalOffset(from.VerticalOffset);
    }
}
