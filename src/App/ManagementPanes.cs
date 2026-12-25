using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace StandardCsvAnonymize.App;

// Layouts and dictionaries use the same adjustable list, rules and editor panes.
internal static class ManagementPanes
{
    internal static bool Shortcut(Key key, ModifierKeys modifiers, TextBox names, TextBox headers,
        DataGrid table, ColumnFilters filters, Action? add = null)
    {
        const ModifierKeys ctrlShift = ModifierKeys.Control | ModifierKeys.Shift;
        switch (key, modifiers)
        {
            case (Key.F, ModifierKeys.Control):
            case (Key.F, ctrlShift):
                var input = modifiers == ctrlShift || !headers.IsVisible ? names : headers;
                if (!input.IsReadOnly) { input.Focus(); input.SelectAll(); }
                break;
            case (Key.L, ctrlShift) when filters.IsVisible:
                if (filters.IsEnabled && filters.ClearFilters.IsEnabled) filters.Reset();
                break;
            case (Key.A, ModifierKeys.Control) when table.IsKeyboardFocusWithin:
                if (table.IsEnabled) table.SelectAll();
                break;
            case (Key.N, ModifierKeys.Control) when add != null:
                add();
                break;
            default: return false;
        }
        return true;
    }

    internal static void Configure(Grid panes, GridSplitter namesSplitter, GridSplitter editorSplitter)
    {
        bool customWidths = false;
        void DefaultWidths()
        {
            double width = panes.ActualWidth - namesSplitter.ActualWidth - editorSplitter.ActualWidth;
            if (width <= 0) return;
            double names = Math.Clamp(width * 0.16, 140, 164);
            double editor = Math.Clamp(width * 0.30, 284, 390);
            panes.ColumnDefinitions[0].Width = new GridLength(names, GridUnitType.Star);
            panes.ColumnDefinitions[2].Width = new GridLength(Math.Max(1, width - names - editor), GridUnitType.Star);
            panes.ColumnDefinitions[4].Width = new GridLength(editor, GridUnitType.Star);
        }

        panes.SizeChanged += (_, e) =>
        {
            if (!customWidths && e.WidthChanged) DefaultWidths();
        };
        foreach (var splitter in new[] { namesSplitter, editorSplitter })
        {
            splitter.DragStarted += (_, _) => customWidths = true;
            splitter.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is Key.Left or Key.Right) customWidths = true;
            };
            splitter.MouseDoubleClick += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Left) return;
                customWidths = false;
                DefaultWidths();
                e.Handled = true;
            };
        }
    }

    internal static void FitRuleColumns(ScrollChangedEventArgs e, DataGridColumn headerColumn,
        DataGridColumn fixedColumn, DataGridColumn methodColumn, DataGridColumn parameterColumn, DataGridColumn reasonColumn)
    {
        if (e.ViewportWidthChange == 0 || e.ViewportWidth <= 0) return;
        // At narrow widths the reason remains available in the editor. Divide
        // the freed space using the viewport, which excludes the scrollbar.
        if (e.ViewportWidth < 540)
        {
            reasonColumn.Visibility = Visibility.Collapsed;
            // The first ScrollChanged can arrive before ActualWidth reflects an
            // explicit pixel width. At that point it still reports MinWidth.
            static double Width(DataGridColumn column) => column.Width.IsAbsolute
                ? Math.Clamp(column.Width.Value, column.MinWidth, column.MaxWidth) : column.ActualWidth;
            double available = e.ViewportWidth - Width(fixedColumn) - Width(methodColumn);
            double header = Math.Max(headerColumn.MinWidth, Math.Floor(available / 2.4));
            headerColumn.Width = new DataGridLength(header);
            parameterColumn.Width = new DataGridLength(Math.Max(parameterColumn.MinWidth, available - header));
        }
        else if (reasonColumn.Visibility == Visibility.Collapsed)
        {
            reasonColumn.Visibility = Visibility.Visible;
            headerColumn.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
            parameterColumn.Width = new DataGridLength(1.4, DataGridLengthUnitType.Star);
        }
    }
}
