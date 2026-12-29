using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace StandardCsvAnonymize.App;

public partial class MainWindow
{
    private bool _fullTabOrder;

    private void ToggleTabOrder(object sender, RoutedEventArgs e) => SetTabOrder(!_fullTabOrder);

    // WPF DataGrid handles Tab inside the current row before the surrounding
    // tab order takes effect. Only leave the read-only grid in compact mode.
    private void GridTab(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || sender is not DataGrid table ||
            GridTabTarget(table, Keyboard.Modifiers) is not { IsVisible: true, IsEnabled: true } next) return;
        e.Handled = true;
        next.Focus();
    }

    internal Control? GridTabTarget(DataGrid table, ModifierKeys modifiers)
    {
        if (_fullTabOrder || modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return null;
        bool back = modifiers == ModifierKeys.Shift;
        if (table == DictionaryPanel.Entries)
        {
            if (back) return DictionaryPanel.Search;
            var entry = DictionaryPanel.EntryEditor;
            if (!entry.IsVisible) return DictionaryPanel.List;
            return entry.IsBatch ? entry.BatchMatchChoice : entry.Term;
        }
        if (table == LibraryPanel.Columns)
        {
            if (back) return LibraryPanel.Search;
            return LibraryPanel.Editor.IsVisible ? LibraryPanel.Editor.Methods : LibraryPanel.List;
        }
        if (table == OptionsPanel.Names) return back ? OptionsPanel.PersonalTab : OptionsPanel.NameInput;
        if (table == Fields) return back || !Editor.IsEnabled ? Search : Editor.Methods;
        return null;
    }

    // Mouse handling is unchanged. F6 restores tab access to secondary commands.
    internal void SetTabOrder(bool full)
    {
        _fullTabOrder = full;
        TabOrder.Content = full ? "Tab 移動　標準  F6" : "Tab 移動　短縮  F6";
        TabOrder.ToolTip = full ? "F6 で一覧・入力・保存を中心に移動します。" :
            "一覧・入力・保存を中心に移動します。補助ボタンや絞り込みへは F6 で標準に切り替えてください。";

        void Secondary(params Control[] controls)
        {
            foreach (var control in controls) control.IsTabStop = full;
        }

        // Keep the file chooser on the welcome page and the dictionary and
        // layout pickers on the CSV page. Export remains an explicit Ctrl+Enter.
        Secondary(WorkTab, LibraryTab, DictionaryTab, SettingsTab, HelpButton,
            FolderSplitter, Folders.Browse, Folders.Refresh, Folders.ClosePane,
            OpenAnother, InputCode, ReloadFile, CloseFile, ReloadGroups, ApplyGroup, SaveGroup, SaveGroupOptions,
            FieldsTab, OriginalTab, MaskedTab, CompareTab, ApplyLayout, Unapply, SaveNew, Update,
            OnlyPending, OnlyPersonal, OnlyMasked, OnlyKept, Approve, OutputCode, OutputLine);
        Secondary(PreviewPanel.Go, PreviewPanel.Previous, PreviewPanel.Next);

        var library = LibraryPanel;
        var dictionary = DictionaryPanel;
        var entry = dictionary.EntryEditor;
        Secondary(library.RefreshButton, library.ImportButton, library.NamesSplitter, library.EditorSplitter,
            library.Find, library.UseButton, library.EditEntry, library.CopyButton, library.RenameButton,
            library.ExportButton, library.DeleteButton, library.Cancel);
        Secondary(dictionary.RefreshButton, dictionary.ImportButton, dictionary.NewGroup,
            dictionary.NamesSplitter, dictionary.EditorSplitter, dictionary.Find, dictionary.WorkButton,
            dictionary.AddEntry, dictionary.EditEntry, dictionary.RemoveEntry, dictionary.CopyButton,
            dictionary.RenameButton, dictionary.ExportButton, dictionary.DeleteButton,
            entry.Cancel, entry.Example, entry.TryMatch, entry.ValueExample, entry.TryMethod);
        foreach (var filters in new[] { library.FilterBar, dictionary.FilterBar, PreviewPanel.FilterBar })
            Secondary(filters.OnlyPending, filters.OnlyPersonal, filters.OnlyMasked, filters.OnlyKept,
                filters.MethodFilter, filters.ClearFilters, filters.SelectVisible);
        foreach (var editor in new[] { Editor, library.Editor, entry.Editor })
            Secondary(editor.ClearButton, editor.RevertButton, editor.NarrowKana, editor.EraseReason, editor.MaxHmacLength);

        var options = OptionsPanel;
        Secondary(options.ResetOptions, options.Licenses, options.Folder, options.RestoreDefaults, options.ExportNames,
            options.ImportNames, options.MoveDown, options.MoveUp, options.ClearName, options.RemoveName);
        foreach (var grid in new DataGrid[] { library.Columns, dictionary.Entries, options.Names })
            KeyboardNavigation.SetTabNavigation(grid, full ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.Once);
    }
}
