using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.App;

public partial class MainWindow
{
    private static DataGridCell? ParentCell(DependencyObject? element)
    {
        while (element is Visual && element is not DataGridCell)
            element = VisualTreeHelper.GetParent(element);
        return element as DataGridCell;
    }

    private void FocusMethod()
    {
        if (!Fields.IsVisible) return;
        if (Fields.SelectedItem is not FieldView selected)
        {
            Search.Focus();
            return;
        }
        var target = Fields.CurrentItem is FieldView current && Fields.SelectedItems.Contains(current)
            ? current : selected;
        Fields.CurrentCell = new DataGridCellInfo(target, MethodColumn);
        Fields.ScrollIntoView(target, MethodColumn);
        Fields.UpdateLayout();
        ParentCell(MethodColumn.GetCellContent(target))?.Focus();
    }

    private void FieldFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_changing || ParentCell(e.NewFocus as DependencyObject) is not { } cell || cell.Column == MethodColumn) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (Fields.IsKeyboardFocusWithin && Fields.CurrentColumn != MethodColumn) FocusMethod();
        });
    }

    private void FieldClick(object sender, MouseButtonEventArgs e)
    {
        if (ParentCell(e.OriginalSource as DependencyObject) is not { } cell || Fields.SelectedItems.Count == 0) return;
        bool dropdown = cell.Column == MethodColumn && Keyboard.Modifiers == ModifierKeys.None;
        Dispatcher.InvokeAsync(() =>
        {
            FocusMethod();
            if (dropdown) OpenMethods();
        });
    }

    private async void FieldKey(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if ((key == Key.Down && Keyboard.Modifiers == ModifierKeys.Alt) ||
            (key is Key.Enter or Key.F4 && Keyboard.Modifiers == ModifierKeys.None))
        {
            e.Handled = true;
            OpenMethods();
        }
        else if (key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None && Editor.IsEnabled)
        {
            e.Handled = true;
            Editor.Methods.Focus();
        }
        else if (key is Key.Left or Key.Right && Keyboard.Modifiers == ModifierKeys.None)
        {
            // Consume the horizontal grid move without changing the selected columns.
            e.Handled = true;
            if (ParentCell(e.OriginalSource as DependencyObject) is { IsEditing: false } cell &&
                cell.Column == MethodColumn)
                await StepSample(key == Key.Right ? 1 : -1);
        }
    }

    internal ContextMenu? OpenMethods()
    {
        if (Fields.SelectedItem is not FieldView selected) return null;
        var row = Fields.CurrentItem as FieldView ?? selected;
        var cell = ParentCell(MethodColumn.GetCellContent(row));
        if (cell == null) return null;
        var menu = new ContextMenu { PlacementTarget = cell, Placement = PlacementMode.Bottom, MinWidth = 170 };
        foreach (var method in Enum.GetValues<Method>())
        {
            var item = new MenuItem
            {
                Header = method == Method.Unset ? "未設定に戻す" : method.Caption(),
                IsChecked = Fields.SelectedItems.Count == 1 && row.Setting.Rule.Method == method,
                Tag = method
            };
            item.Click += (_, _) =>
            {
                menu.IsOpen = false;
                if (method == Method.Unset) Commit(Rule.Unset);
                else if (method is Method.Blank or Method.Keep) Editor.ApplySimple(method);
                else Editor.StartEditing(method);
            };
            menu.Items.Add(item);
        }
        var initial = menu.Items.Cast<MenuItem>().FirstOrDefault(item => item.IsChecked) ?? (MenuItem)menu.Items[0];
        menu.Opened += (_, _) => initial.Focus();
        menu.IsOpen = true;
        return menu;
    }
}
