using System.IO;
using StandardCsvAnonymize.App;
using StandardCsvAnonymize.Infrastructure;

internal static partial class Program
{
    private static async Task VerifyDictionaryPage(MainWindow w, Workspace vm, TestDialogs dialogs,
        GroupStore store, string root, RenderView render)
    {
        var panel = w.DictionaryPanel;
        var original = w.CurrentGroup!;
        var plan = vm.Plan();
        var previousPrompts = dialogs.GroupPrompts;
        w.DictionaryTab.IsChecked = true;
        await render("dictionary");
        Check(panel.Details.IsVisible && panel.NameLabel.Text == original.Name && panel.Entries.Items.Count == 3 &&
            panel.Summary.Text.Contains("保持 1 項目") && !panel.RemoveEntry.IsEnabled, "Inspect a saved dictionary");
        Click(panel.RefreshButton);
        await render();
        Check(panel.NameLabel.Text == original.Name && panel.Entries.Items.Count == 3 &&
            vm.Plan().SequenceEqual(plan) && !w.ReloadGroups.IsVisible, "Reload from management without changing CSV settings");
        panel.Search.Text = "該当なし";
        Check(panel.Entries.Items.Count == 0 && panel.NoEntries.IsVisible, "No matching entries");
        panel.Search.Clear();
        dialogs.Name = "確認用";
        Click(panel.CopyButton);
        await render();
        Check(w.CurrentGroup?.Name == dialogs.Name && panel.List.Items.Count == 2 &&
            store.Read(dialogs.Name).Entries.SequenceEqual(original.Entries), "Duplicate and select");
        dialogs.Name = "発送用";
        Click(panel.RenameButton);
        await render();
        Check(!store.Names().Contains("確認用") && (string)w.Groups.SelectedValue == "発送用" &&
            (string)panel.List.SelectedItem == "発送用", "Rename selects the new dictionary in both places");
        panel.Find.Text = "取引先";
        Check(panel.List.Items.Count == 1 && w.CurrentGroup?.Name == "発送用" && !panel.DeleteButton.IsVisible,
            "Search hides actions on a filtered-out dictionary without applying another one");
        panel.List.SelectedIndex = 0;
        await render();
        Check((string)w.Groups.SelectedValue == original.Name && w.CurrentGroup?.Name == original.Name, "List selection sync");
        Click(panel.WorkButton);
        await render();
        Check(w.Groups.IsVisible && w.DictionaryActions.IsVisible, "Use the dictionary selector on the CSV page");
        w.Groups.SelectedValue = "発送用";
        await render();
        w.DictionaryTab.IsChecked = true;
        await render();
        Check(panel.Find.Text == "" && (string)panel.List.SelectedItem == "発送用", "Dropdown reveals hidden dictionary");
        w.Width = 960;
        w.Height = 610;
        panel.Search.Text = "注文";
        await render("dictionary-small");
        Check(panel.Entries.Items.Count == 1 && panel.DeleteButton.IsVisible && panel.WorkButton.IsVisible,
            "Filtered entries and management buttons in a narrow window");
        Check(panel.Entries.Columns[1].ActualWidth >= 78 && panel.Entries.Columns[2].ActualWidth >= 118 &&
            panel.Entries.Columns.Where(c => c.Visibility == System.Windows.Visibility.Visible)
                .Sum(c => c.ActualWidth) <= panel.Entries.ActualWidth + 1,
            "Both the match and method columns stay readable at minimum window size");
        panel.Entries.SelectedIndex = 0;
        Check(panel.SelectedEntry?.Header == "注文ID", "Remove the filtered header, not the first in storage");
        dialogs.Accept = false;
        Click(panel.RemoveEntry);
        Check(store.Read(dialogs.Name).Entries.Length == 3 && dialogs.LastQuestion.Contains("注文ID"), "Cancel entry deletion");
        dialogs.Accept = true;
        Click(panel.RemoveEntry);
        await render();
        var updated = store.Read(dialogs.Name);
        Check(updated.Entries.Length == 2 && updated.Entries.All(e => e.Header != "注文ID") &&
            panel.Entries.Items.Count == 2 && !panel.RemoveEntry.IsEnabled, "Delete only the selected entry");
        Check(store.Read(original.Name).Entries.Length == 3, "Editing a copy does not change the source");
        dialogs.Path = Path.Combine(root, "dictionary-share.json");
        dialogs.Accept = false;
        Click(panel.ExportButton);
        await render();
        Check(!File.Exists(dialogs.Path) && dialogs.LastQuestion.Contains("平文"), "Review sensitive fields before sharing");
        dialogs.Accept = true;
        Click(panel.ExportButton);
        await render();
        string json = File.ReadAllText(dialogs.Path);
        Check(!json.Contains(root) && !json.Contains(vm.Key.Reveal()) && !json.Contains("サンプル") &&
            GroupStore.Import(dialogs.Path).Entries.SequenceEqual(updated.Entries), "Only dictionary metadata and rules exported");
        dialogs.Name = "受取用";
        Click(panel.ImportButton);
        await render("dictionary-imported");
        Check(w.CurrentGroup?.Name == dialogs.Name && panel.List.Items.Count == 3 &&
            store.Read(dialogs.Name).Entries.SequenceEqual(updated.Entries), "Import as new");
        dialogs.Accept = false;
        Click(panel.DeleteButton);
        Check(store.Names().Length == 3 && dialogs.LastQuestion.Contains("取り消せません"), "Cancel dictionary deletion");
        dialogs.Accept = true;
        Click(panel.DeleteButton);
        await render();
        Check(w.CurrentGroup == null && panel.List.Items.Count == 2 && panel.Intro.IsVisible, "Reset after deletion");
        panel.List.SelectedItem = "発送用";
        await render();
        Click(panel.DeleteButton);
        await render();
        Check(store.Names().SequenceEqual([original.Name]), "Only original remains");
        panel.List.SelectedItem = original.Name;
        await render();
        Click(panel.WorkButton);
        w.Width = 1240;
        w.Height = 820;
        await render();
        Check(w.WorkPage.IsVisible && vm.Plan().SequenceEqual(plan) && previousPrompts == dialogs.GroupPrompts,
            "Managing dictionaries never applies rules to the open CSV");

        // A deleted dictionary must not leave the only remaining copy of the user's work marked as saved.
        w.DictionaryTab.IsChecked = true;
        dialogs.Name = "作業用";
        Click(panel.CopyButton);
        await render();
        Click(panel.WorkButton);
        Click(w.ApplyGroup);
        await render();
        Check(vm.Ready && !vm.Dirty, "Rules can be restored from the active dictionary");
        var restored = vm.Plan();
        w.DictionaryTab.IsChecked = true;
        dialogs.Name = "作業用変更後";
        Click(panel.RenameButton);
        await render();
        Check(!vm.Dirty, "Renamed file still backs the applied rules");
        panel.Entries.SelectedIndex = 0;
        Click(panel.RemoveEntry);
        await render();
        Check(vm.Dirty && vm.Plan().SequenceEqual(restored), "Removing a used entry protects the remaining in-memory copy");
        Click(panel.WorkButton);
        Click(w.SaveGroup);
        await render();
        Check(!vm.Dirty && w.CurrentGroup?.Entries.Length == 3, "Saving the rules again clears the warning");
        w.DictionaryTab.IsChecked = true;
        Click(panel.DeleteButton);
        await render();
        Click(panel.WorkButton);
        dialogs.Accept = false;
        Click(w.CloseFile);
        Check(vm.Dirty && vm.Plan().SequenceEqual(restored) && dialogs.LastQuestion.Contains("破棄"),
            "Refuse loss of unsaved rules after deleting a dictionary");
        dialogs.Accept = true;
        Click(w.CloseFile);
        await render();
    }
}
