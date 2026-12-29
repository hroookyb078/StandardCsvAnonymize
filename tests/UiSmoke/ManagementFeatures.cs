using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using StandardCsvAnonymize.App;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

internal static partial class Program
{
    private static async Task VerifyManagement(string root, RenderView render)
    {
        var profile = new SettingsProfile(Path.Combine(root, "managed"));
        string folder = profile.Defaults.LayoutFolder;
        profile.Save(profile.Defaults with { AutoApply = true });
        var library = new LayoutStore(folder);
        var groups = new GroupStore(folder);
        var layout = Mapping.Create("一覧 1", ["項目"], [new("項目", new Rule(Method.Blank, new()), Origin.Manual)]);
        var second = Mapping.Create("一覧 2", ["別列"], Mapping.Empty(["別列"]));
        var untouched = second with { Name = "保管", Id = Guid.NewGuid() };
        library.Save(layout);
        library.Save(second);
        library.Save(untouched);
        var source = MaskingGroup.Create("共有 1") with
        {
            Entries =
            [
                new("番号", Method.Keep, new(), "そのまま"),
                new("氏名", Method.FixedValue, new(Value: "ｻﾝﾌﾟﾙ"), "共有", HeaderMatch.Contains),
                new("番号", Method.Blank, new(), Match: HeaderMatch.Suffix),
                new("部署", Method.HmacSha256, new(), "匿名化", HeaderMatch.Prefix)
            ]
        };
        groups.Save(source);
        groups.Save(MaskingGroup.Create("共有 2"));
        groups.Save(MaskingGroup.Create("保管"));
        string csv = Path.Combine(profile.Folder, "一覧.csv");
        File.WriteAllText(csv, "項目\r\nA\r\n");
        var dialogs = new TestDialogs { Path = csv };
        var w = new MainWindow(profile.Folder, dialogs)
        {
            ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -12000, Top = -12000, Width = 1260, Height = 815
        };
        var vm = (Workspace)w.DataContext;
        var dict = w.DictionaryPanel;
        var forms = w.LibraryPanel;
        var edit = dict.EntryEditor;
        var table = dict.Entries;
        w.Show();
        await render(null, w);
        Click(w.OpenFirst);
        await render(null, w);
        var plan = vm.Plan();
        Check(vm.Active?.Id == layout.Id, "Synthetic layout auto-applies");

        void KeyOn(UIElement target, Key key) => target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(w), Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

        bool Compact() => !w.OpenAnother.IsTabStop && !w.ApplyGroup.IsTabStop && !w.OnlyPersonal.IsTabStop &&
            w.Search.IsTabStop && w.Editor.Methods.IsTabStop && w.Editor.Commit.IsTabStop && w.Editor.Reason.IsTabStop &&
            !w.PreviewPanel.Go.IsTabStop && w.PreviewPanel.HeaderInput.IsTabStop && !w.OptionsPanel.ResetOptions.IsTabStop &&
            !dict.EditEntry.IsTabStop && !forms.RefreshButton.IsTabStop && !forms.NamesSplitter.IsTabStop &&
            !dict.FilterBar.SelectVisible.IsTabStop && !edit.TryMethod.IsTabStop && edit.Term.IsTabStop &&
            KeyboardNavigation.GetTabNavigation(table) == KeyboardNavigationMode.Once;
        Check(Compact() && !w.Run.IsTabStop && w.GridTabTarget(w.Fields, ModifierKeys.Shift) == w.Search &&
            w.GridTabTarget(w.OptionsPanel.Names, ModifierKeys.None) == w.OptionsPanel.NameInput, "Compact tab navigation is the default");
        KeyOn(w.Search, Key.F6);
        Check(w.GridTabTarget(table, ModifierKeys.None) == null && w.ApplyGroup.IsTabStop && w.OnlyPersonal.IsTabStop && forms.RefreshButton.IsTabStop &&
            dict.FilterBar.SelectVisible.IsTabStop && edit.TryMethod.IsTabStop && forms.NamesSplitter.IsTabStop &&
            !w.Run.IsTabStop, "F6 restores secondary keyboard commands without tabbing to CSV export");
        Click(w.TabOrder);
        Check(Compact(), "Return to compact navigation");

        async Task ExerciseMenu(ManagementFileList list, object row, string path)
        {
            var selected = list.SelectedItems.Cast<object>().ToArray();
            Check(!list.PrepareMenu(null) && !list.PrepareMenu("MISSING") && list.PrepareMenu(row), "Menu row validation");
            foreach (var action in Enum.GetValues<ManagedFileAction>())
            {
                var menu = list.ContextMenu!.Items.OfType<MenuItem>()
                    .Single(m => AutomationProperties.GetAutomationId(m) == "Managed" + action);
                Check(menu.IsEnabled && list.PrepareMenu(row), "Context menu available");
                menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await render(null, w);
                Check(action switch
                {
                    ManagedFileAction.Explorer => dialogs.InExplorer is { IsFolder: false } file && file.FullPath == path,
                    ManagedFileAction.Editor => dialogs.InEditor == path,
                    _ => dialogs.Copied == path
                }, "Use the indicated file, not the first selected row: " + action);
                Check(list.SelectedItems.Cast<object>().SequenceEqual(selected), "File operations preserve selection");
            }
        }

        w.DictionaryTab.IsChecked = true;
        dict.List.SelectedItem = source.Name;
        await render(null, w);
        table.SelectedIndex = 0;
        table.SelectedItems.Add(table.Items[2]);
        Check(w.GridTabTarget(table, ModifierKeys.None) == edit.BatchMatchChoice &&
              w.GridTabTarget(table, ModifierKeys.Shift) == dict.Search &&
              w.GridTabTarget(table, ModifierKeys.Control) == null, "Compact dictionary batch traversal");
        edit.BatchMatchChoice.SelectedValue = HeaderMatch.Prefix;
        Check(edit.HasDraft && !edit.Save.IsEnabled && edit.Message.Text.Contains("同じ語句") && !dict.RemoveEntry.IsEnabled,
            "Conflicting targets inside the selection are not writable");
        Check(dict.List.PrepareMenu(source.Name) && !dict.List.ContextMenu!.Items.OfType<MenuItem>().Last().IsEnabled,
            "Disable external editor while there is a draft");
        dialogs.Accept = false;
        dict.List.SelectedItems.Add("共有 2");
        await render(null, w);
        Check(dict.List.SelectedItems.Count == 1 && dict.Details.IsVisible && edit.HasDraft && table.SelectedItems.Count == 2,
            "Decline multi-file selection without losing a batch edit");
        dialogs.Accept = true;
        Click(edit.Cancel);
        table.SelectedItems.Remove(table.Items[2]);
        table.SelectedItems.Add(table.Items[1]);
        edit.BatchMatchChoice.SelectedValue = HeaderMatch.Suffix;
        Check(!edit.Save.IsEnabled && edit.Message.Text.Contains("選択外"), "Condition collides with an unselected row");
        edit.BatchMatchChoice.SelectedValue = HeaderMatch.Prefix;
        Check(edit.Save.IsEnabled && !edit.Editor.SavedChanges, "Match-only batch allowed for mixed methods");
        await render("batch-match", w);
        dialogs.Accept = false;
        Click(edit.Save);
        Check(edit.HasDraft && dialogs.LastQuestion.Contains("前方一致") && groups.Read(source.Name).Entries.SequenceEqual(source.Entries),
            "Cancel match changes");
        dialogs.Accept = true;
        Click(edit.Save);
        await render(null, w);
        var changed = groups.Read(source.Name).Entries;
        Check(table.SelectedItems.Count == 2 && !edit.HasDraft && changed[0] == source.Entries[0] with { Match = HeaderMatch.Prefix } &&
            changed[1] == source.Entries[1] with { Match = HeaderMatch.Prefix } &&
            changed.Skip(2).SequenceEqual(source.Entries.Skip(2)), "Match-only save retains selection, reasons and parameters");
        edit.BatchMatchChoice.SelectedValue = HeaderMatch.Prefix;
        Check(!edit.HasDraft && !edit.Save.IsEnabled, "Matching the common value is not a change");
        edit.BatchMatchChoice.SelectedIndex = 0;
        table.UnselectAll();
        table.SelectedIndex = 1;
        Check(w.GridTabTarget(table, ModifierKeys.None) == edit.Term, "Tab leaves the row for the selected term");
        string path = groups.ManagedPath(source.Name);
        var before = File.ReadAllBytes(path);
        async Task Try(string input, string expected)
        {
            edit.ValueExample.Text = input;
            Click(edit.TryMethod);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (edit.MethodResult.Text.Length == 0) await Task.Delay(10, timeout.Token);
            Check(edit.MethodResult.Text.Contains(expected), "Trial result matches the configured operation");
        }
        await Try("DEMO_INPUT", "ｻﾝﾌﾟﾙ");
        Check(!edit.HasDraft && !edit.Save.IsEnabled, "Trying a value leaves the dictionary clean");
        await Try("", "（空欄）");
        edit.Editor.IncludeEmpty.IsChecked = true;
        Check(edit.MethodResult.Text == "", "Changing parameters clears previous trial");
        await Try("", "ｻﾝﾌﾟﾙ");
        edit.Editor.Methods.SelectedValue = Method.RoundNumber;
        await Try("58歳", "50歳");
        edit.Example.Text = "氏名カナ";
        Click(edit.TryMatch);
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            while (edit.Result.Text.Length == 0) await Task.Delay(10, timeout.Token);
        Check(edit.MethodResult.Text.Contains("50歳") && edit.Result.Text.Contains("この項目"), "Both trials are independent");
        await render("method-trial", w);
        edit.Editor.Methods.SelectedValue = Method.RegexReplace;
        edit.Editor.Pattern.Text = "[";
        Check(!edit.TryMethod.IsEnabled && edit.MethodResult.Text.Length == 0, "Invalid parameter cannot be tested");
        edit.Editor.Pattern.Text = "[0-9]+";
        edit.Editor.Replacement.Text = "XX";
        await Try("A123", "AXX");
        edit.Editor.Methods.SelectedValue = Method.HmacSha256;
        edit.Editor.HmacEncoding.SelectedValue = HmacFormat.Digits;
        edit.Editor.HmacLength.Text = "12";
        await Try("DEMO_INPUT", edit.Editor.CurrentRule.Compile(vm.Key)("DEMO_INPUT"));
        Check(edit.Editor.Secret.Text == "" && before.SequenceEqual(File.ReadAllBytes(path)), "Session key and trials remain out of storage");
        edit.ValueExample.Text = vm.Key.Reveal();
        Check(!edit.TryMethod.IsEnabled && edit.ValueExample.Text == "" && !edit.MethodResult.Text.Contains(vm.Key.Reveal()),
            "Clear the session key from trial input");
        edit.Example.Text = vm.Key.Reveal();
        Check(!edit.TryMatch.IsEnabled && edit.Example.Text == "" && !edit.Result.Text.Contains(vm.Key.Reveal()),
            "Clear the session key from header examples");
        Click(edit.Cancel);
        Check(!edit.HasDraft && edit.ValueExample.Text == "" && edit.MethodResult.Text == "", "Clear temporary input on cancel");
        await Try("DEMO_INPUT", "ｻﾝﾌﾟﾙ");
        w.WorkTab.IsChecked = true;
        Check(edit.ValueExample.Text == "" && edit.MethodResult.Text == "", "Trial data cleared on page change");
        w.DictionaryTab.IsChecked = true;
        await render(null, w);
        dict.Search.Text = "番号";
        table.SelectAll();
        dialogs.Accept = false;
        Click(dict.RemoveEntry);
        Check(dialogs.LastQuestion.Contains("2 項目") && before.SequenceEqual(File.ReadAllBytes(path)), "Cancel condition deletion");
        dialogs.Accept = true;
        KeyOn(table, Key.Delete);
        await render(null, w);
        Check(groups.Read(source.Name).Entries.SequenceEqual([changed[1], changed[3]]) &&
            !File.ReadAllText(path).Contains("DEMO_INPUT"), "Delete only selected visible conditions and never persist the trial");

        dict.Find.Text = "共有";
        dict.List.SelectAll();
        await render("group-selection", w);
        Check(dict.SelectedFiles.IsVisible && dict.SelectedFiles.Names.Items.Count == 2 &&
            !dict.Details.IsVisible && !dict.FilterBar.IsVisible, "Multi-file selection hides entry actions and filters");
        await ExerciseMenu(dict.List, "共有 2", groups.ManagedPath("共有 2"));
        dialogs.Accept = false;
        Click(dict.SelectedFiles.RemoveFiles);
        Check(dialogs.LastQuestion.Contains("2 件") && dialogs.LastQuestion.Contains("共有 2") &&
            !dialogs.LastQuestion.Contains("保管") && groups.Names().Length == 3, "Confirm only selected dictionaries");
        dialogs.Accept = true;
        Click(dict.SelectedFiles.RemoveFiles);
        await render(null, w);
        Check(groups.Names().SequenceEqual(["保管"]) && w.CurrentGroup == null && dict.List.Items.Count == 1,
            "Delete all filtered dictionaries and clear CSV selection");

        w.LibraryTab.IsChecked = true;
        forms.Find.Text = "一覧";
        forms.Columns.SelectedIndex = 0;
        await render(null, w);
        Check(w.GridTabTarget(forms.Columns, ModifierKeys.None) == forms.Editor.Methods &&
            w.GridTabTarget(forms.Columns, ModifierKeys.Shift) == forms.Search, "Compact layout traversal");
        forms.Editor.Reason.Text = "DEMO_EDIT";
        dialogs.Accept = false;
        forms.List.SelectAll();
        await render(null, w);
        Check(forms.List.SelectedItems.Count == 1 && forms.Details.IsVisible && !forms.SelectedFiles.IsVisible &&
            forms.HasDraft && forms.Editor.Reason.Text == "DEMO_EDIT", "Decline multi-layout selection and retain the draft");
        Click(forms.Cancel);
        dialogs.Accept = true;
        forms.List.SelectAll();
        w.Width = 960;
        w.Height = 610;
        await render("layout-selection-small", w);
        Check(forms.SelectedFiles.IsVisible && !forms.Details.IsVisible && !forms.FilterBar.IsVisible &&
            forms.SelectedFiles.Names.Items.Count == 2 && forms.SelectedFiles.RemoveFiles.ActualWidth > 80, "Layout batch in minimum width");
        var target = (LayoutView)forms.List.SelectedItems[1]!;
        await ExerciseMenu(forms.List, target, library.ManagedPath(target.Layout.Id));
        dialogs.Accept = false;
        KeyOn(forms.List, Key.Delete);
        Check(dialogs.LastQuestion.Contains("一覧 1") && dialogs.LastQuestion.Contains("一覧 2") &&
            library.Read().Layouts.Length == 3, "Cancel multi-layout deletion");
        dialogs.Accept = true;
        Click(forms.SelectedFiles.RemoveFiles);
        await render(null, w);
        Check(library.Read().Layouts.Single().Id == untouched.Id && vm.Active == null && vm.Dirty &&
            vm.Plan().SequenceEqual(plan), "Remove selected layouts and protect unsaved CSV settings");
        forms.Find.Clear();
        await render(null, w);
        Check(forms.Details.IsVisible && !forms.SelectedFiles.IsVisible, "Return to file editing");
        Check(dialogs.Notifications.Count == 0, "Unexpected file-management notification");
        w.Close();
    }
}
