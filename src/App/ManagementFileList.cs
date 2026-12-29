using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace StandardCsvAnonymize.App;

internal enum ManagedFileAction { Explorer, CopyPath, Editor }

// The context target is the row under the pointer (or keyboard focus), never
// the first member of a multi-selection. Right-click must not load another file.
public sealed class ManagementFileList : ListBox
{
    private object? _target;
    private readonly TextBlock _caption = new() { MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly MenuItem _editor;
    internal bool Editing { get; set; }
    internal event Action<object, ManagedFileAction>? FileRequested;
    internal event Action? DeleteRequested;

    public ManagementFileList()
    {
        SelectionMode = SelectionMode.Extended;
        ToolTip = "Ctrl・Shift で複数選択、Delete で削除。右クリックまたは Shift+F10 でファイル操作。";
        ContextMenu = new ContextMenu();
        ContextMenu.Items.Add(new MenuItem { Header = _caption, IsEnabled = false });
        ContextMenu.Items.Add(new Separator());
        AddAction("エクスプローラーで開く", ManagedFileAction.Explorer);
        AddAction("パスをコピー", ManagedFileAction.CopyPath);
        _editor = AddAction("既定のエディタで開く", ManagedFileAction.Editor);
    }

    private MenuItem AddAction(string label, ManagedFileAction action)
    {
        var item = new MenuItem { Header = label };
        AutomationProperties.SetAutomationId(item, "Managed" + action);
        item.Click += (_, _) =>
        {
            if (_target != null && Items.Contains(_target) && (action != ManagedFileAction.Editor || !Editing))
                FileRequested?.Invoke(_target, action);
        };
        ContextMenu.Items.Add(item);
        return item;
    }

    internal bool PrepareMenu(object? target)
    {
        _target = target;
        if (target == null || !Items.Contains(target)) return false;
        _caption.Text = target is LayoutView view ? view.Name : (string)target;
        _caption.ToolTip = _caption.Text;
        _editor.IsEnabled = !Editing;
        _editor.ToolTip = Editing ? "編集中の項目を保存または取り消してください。" : "JSON ファイルを既定のアプリで開きます。";
        ToolTipService.SetShowOnDisabled(_editor, true);
        return true;
    }

    protected override void OnPreviewMouseRightButtonDown(MouseButtonEventArgs e)
    {
        // Let the subsequent MouseRightButtonUp open the menu without changing selection.
        e.Handled = true;
    }

    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        var row = e.OriginalSource is DependencyObject source ? ContainerFromElement(this, source) as ListBoxItem : null;
        var target = row?.Content ?? (e.CursorLeft < 0 ? SelectedItem : null);
        if (!PrepareMenu(target)) e.Handled = true;
        else base.OnContextMenuOpening(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat && !Editing && SelectedItems.Count != 0) DeleteRequested?.Invoke();
            e.Handled = true;
        }
        else base.OnPreviewKeyDown(e);
    }

    internal void SelectOnly(object? item)
    {
        if (SelectedItems.Count > 1) UnselectAll();
        SelectedItem = item;
        if (item != null) ScrollIntoView(item);
    }
}
