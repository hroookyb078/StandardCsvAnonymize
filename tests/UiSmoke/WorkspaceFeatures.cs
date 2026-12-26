using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using StandardCsvAnonymize.App;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

internal static partial class Program
{
    private delegate Task RenderView(string? name = null, Window? window = null);

    private static async Task VerifyWorkspaceFeatures(MainWindow w, Workspace vm, TestDialogs dialogs,
        string root, string layoutFolder, RenderView render)
    {
        var settings = w.OptionsPanel;
        settings.AutoApply.IsChecked = true;
        settings.PersonalTab.IsSelected = true;
        settings.NameInput.Text = "備考";
        settings.Category.SelectedValue = PersonalCategory.Caution;
        settings.Match.SelectedValue = MatchMode.Exact;
        Click(settings.AddName);
        Click(settings.SaveOptions);
        await render();
        w.WorkTab.IsChecked = true;
        Click(w.CloseFile);
        dialogs.Name = "取引先共有用";
        w.DictionaryTab.IsChecked = true;
        await render("dictionary-start");
        Check(w.DictionaryPanel.IsVisible && !w.WorkPage.IsVisible && w.DictionaryPanel.NewGroup.IsVisible &&
            w.DictionaryPanel.RefreshButton.IsVisible && !w.Groups.IsVisible && !w.ReloadGroups.IsVisible, "Dictionary management");
        Click(w.DictionaryPanel.NewGroup);
        await render();
        var files = new GroupStore(layoutFolder);
        Check(w.CurrentGroup?.Name == dialogs.Name && files.Read(dialogs.Name).Entries.Length == 0,
            "Explicitly create empty group before opening a CSV");

        await render("dictionary-empty");
        Click(w.DictionaryPanel.WorkButton);
        await render();
        Check(w.Groups.IsVisible && w.Groups.IsEnabled && w.ReloadGroups.IsVisible && w.DictionaryHint.IsVisible &&
            !w.FileBar.IsVisible && !w.ApplyGroup.IsVisible && !w.SaveGroup.IsVisible && !w.SaveGroupOptions.IsVisible,
            "Choose a dictionary before opening, with CSV actions hidden");
        w.Groups.SelectedIndex = 0;
        Check(w.CurrentGroup == null, "Clear a preselected dictionary");
        w.Groups.SelectedValue = dialogs.Name;
        await render();
        Click(w.ReloadGroups);
        await render();
        Check(w.CurrentGroup?.Name == dialogs.Name && (string)w.DictionaryPanel.List.SelectedItem == dialogs.Name &&
            !vm.Loaded, "Welcome reload preserves the preselection without opening a file");
        var folder = Directory.CreateDirectory(Path.Combine(root, "営業データ")).FullName;
        var child = Directory.CreateDirectory(Path.Combine(folder, "受注一覧")).FullName;
        var a = Path.Combine(child, "注文.csv");
        var b = Path.Combine(folder, "発送.CSV");
        var other = Path.Combine(folder, "説明.txt");
        File.WriteAllText(a, "氏名,年齢,口座番号,備考,注文ID\nテスト甲,23,1001,例1,A1\nテスト乙,35,1002,例2,A2\nテスト丙,49,1003,例3,A3\n");
        File.WriteAllText(b, "注文ID,氏名,配送区分\nB1,サンプル,通常");
        File.WriteAllText(other, "CSV 以外");
        dialogs.Path = folder;
        Click(w.OpenFirstFolder);
        await render("folder-start");
        Check(w.Folders.IsVisible && !vm.Loaded, "Opening a folder does not open its first file");
        w.Width = 960;
        w.Height = 610;
        await render("folder-welcome-small");
        Check(w.DictionaryHint.IsVisible && w.Groups.ActualWidth >= 110 &&
            w.OpenFirstFolder.TranslatePoint(new Point(0, w.OpenFirstFolder.ActualHeight), w.Welcome).Y < w.Welcome.ActualHeight - 65,
            "The dictionary and open buttons fit in the minimum welcome view");
        w.Width = 1240;
        w.Height = 820;
        await render();
        var parent = w.Folders.Root!;
        var branch = parent.Children!.Single(n => n.Item!.IsFolder);
        var textNode = parent.Children!.Single(n => n.Item!.FullPath == other);
        var bNode = parent.Children!.Single(n => n.Item!.FullPath == b);
        Check(parent.Expanded && branch.Children is [{ IsItem: false }] && !branch.Expanded, "Only enumerate current level");
        w.Folders.Activate(textNode);
        Check(!vm.Loaded && w.Status.Text.Contains("CSV"), "Non-CSV files never launch");
        var rootItem = (TreeViewItem)w.Folders.Tree.ItemContainerGenerator.ContainerFromItem(parent);
        var subItem = (TreeViewItem)rootItem.ItemContainerGenerator.ContainerFromItem(branch);
        var toggle = MainWindow.Descendant<ToggleButton>(subItem)!;
        var provider = (IToggleProvider)new ToggleButtonAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!;
        provider.Toggle();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await render();
        while (branch.Loading) await Task.Delay(20, timeout.Token);
        await render("folder-expanded");
        Check(branch.Expanded && branch.Children is [{ Item.FullPath: var p }] && p == a, "Lazy expansion");
        provider.Toggle();
        await render();
        Check(!branch.Expanded && toggle.IsChecked == false, "Collapse using chevron");
        LeftClick(FindHeader(subItem, branch)!);
        await render();
        var aNode = branch.Children!.Single();
        var row = FindHeader(w.Folders.Tree, aNode) ?? throw new InvalidOperationException("CSV row missing");
        var menu = row.ContextMenu!;
        menu.PlacementTarget = row;
        await render();
        Check(menu.Items.Count == 3 && menu.DataContext == aNode, "Menu bound to right-clicked item");
        void InvokeMenu(int index) => ((MenuItem)menu.Items[index]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        InvokeMenu(1);
        InvokeMenu(2);
        while (dialogs.InExplorer == null) await Task.Delay(10, timeout.Token);
        Check(dialogs.Copied == a && dialogs.InExplorer?.FullPath == a && !vm.Loaded, "Show in Explorer and copy without opening");
        InvokeMenu(0);
        await render("folder-fields");
        Check(vm.Data?.Path == a && vm.SampleNumber == 1 && !w.PreviousSample.IsEnabled && w.NextSample.IsEnabled,
            "Context menu Open loads sample 1");
        Check(vm.Fields.Select(f => f.CandidateMark).SequenceEqual(["●", "●", "▲", "▲", ""]) &&
            vm.Fields.Select(f => f.OrangeMark).SequenceEqual([false, true, false, true, false]), "Four marks and colors");
        w.OnlyPersonal.IsChecked = true;
        Check((string)w.OnlyPersonal.Content == "候補" && w.Fields.Items.Count == 4, "Candidate filter");
        await VerifySplitter(w, render);
        Check(w.Search.ActualWidth >= 90 && w.Layouts.ActualWidth >= 90, "Narrow document controls");
        Check(w.Fields.Columns[1].ActualWidth >= 50 && w.Fields.Columns[2].ActualWidth >= 62 &&
            w.OnlyKept.IsVisible && w.Filters.ActualWidth <= w.Fields.ActualWidth, "Narrow column labels and filters");
        w.Width = 1240;
        w.Height = 820;
        w.OnlyPersonal.IsChecked = false;
        w.Fields.SelectedIndex = 0;
        w.Editor.Methods.SelectedValue = Method.FixedValue;
        w.Editor.Fixed.Text = "匿名";
        Click(w.NextSample);
        await render();
        Check(vm.Fields[0].Before == "テスト乙" && w.Editor.Before.Text == "テスト乙" && w.Editor.After.Text == "匿名" &&
            w.Editor.HasDraft && !w.SaveNew.IsEnabled && !w.SaveGroup.IsEnabled, "Keep the editor draft on sample change");
        Click(w.LastSample);
        await render();
        Check(vm.SampleNumber == 3 && !w.LastSample.IsEnabled && !w.NextSample.IsEnabled &&
            w.Editor.BeforeLabel.Text.Contains("3") && vm.Fields[4].Before == "A3", "Last sample");
        Click(w.PreviousSample);
        Click(w.FirstSample);
        await render();
        Check(vm.SampleNumber == 1 && w.Editor.Fixed.Text == "匿名" && w.Fields.SelectedIndex == 0, "First sample");
        Click(w.Editor.Commit);
        w.Fields.SelectedIndex = 4;
        w.Editor.Methods.SelectedValue = Method.Keep;
        Click(w.Editor.Commit);
        Click(w.LastSample);
        await render();
        Check(vm.Fields[0].After == "匿名" && vm.Fields[4].After == "A3", "Samples refresh both columns");
        Check(w.SaveNew.IsEnabled && !w.Run.IsEnabled && vm.Pending == 3, "Incomplete layout save without export");
        dialogs.Accept = false;
        LeftClick(FindHeader(w.Folders.Tree, bNode)!);
        Check(vm.Data?.Path == a && dialogs.LastQuestion.Contains("破棄"), "Changing CSV respects unsaved edits");
        dialogs.Accept = true;
        Click(w.SaveGroup);
        await render();
        var saved = files.Read(dialogs.Name);
        Check(saved.Entries.Length == 2 && saved.Entries[1].Method == Method.Keep, "Store only confirmed columns");
        dialogs.Name = "作業途中";
        Click(w.SaveNew);
        await render();
        Check(w.Update.IsEnabled && vm.Pending == 3 && !vm.Dirty, "Save incomplete");
        var partial = vm.Active!;
        w.Groups.SelectedIndex = 0;
        Check(w.CurrentGroup == null, "Deselect group");
        w.Groups.SelectedValue = saved.Name;
        await render();
        Check(w.CurrentGroup?.Name == saved.Name && dialogs.GroupPrompts == 0, "Select stored group without implicit apply");

        dialogs.Accept = false;
        LeftClick(FindHeader(w.Folders.Tree, bNode)!);
        await render();
        Check(vm.Data?.Path == b && dialogs.GroupPrompts == 1 && vm.Pending == 3 && !w.NextSample.IsEnabled,
            "Decline cross-file template; one row disables navigation");
        dialogs.Accept = true;
        Click(w.ApplyGroup);
        await render("group-applied");
        Check(vm.Pending == 1 && vm.Fields[0].Keep && vm.Fields[1].After == "匿名" && vm.Fields[1].MaskConfirmed,
            "Group rules follow headers across reordering");
        w.Fields.SelectedIndex = 1;
        w.Editor.Methods.SelectedValue = Method.Blank;
        Click(w.Editor.Commit);
        w.Fields.SelectedIndex = 2;
        w.Editor.Methods.SelectedValue = Method.Keep;
        Click(w.Editor.Commit);
        dialogs.Choice = null;
        Click(w.SaveGroup);
        await render();
        Check(dialogs.Conflicts == 1 && files.Read(saved.Name).Entries.SequenceEqual(saved.Entries), "Cancel entire update");
        dialogs.Choice = 1;
        Click(w.SaveGroup);
        await render();
        Check(files.Read(saved.Name).Entries is [{ Method: Method.Blank }, _, _] && !vm.Dirty, "Update and add together");
        int prompts = dialogs.GroupPrompts;
        LeftClick(FindHeader(w.Folders.Tree, aNode)!);
        await render("group-priority");
        Check(dialogs.GroupPrompts == prompts && vm.Active?.Id == partial.Id && vm.Pending == 3 &&
            vm.Fields[0].After == "匿名" && vm.Fields[1].Status == "未設定" && !w.Run.IsEnabled, "Exact partial layout wins");
        w.Fields.SelectedIndex = 3;
        w.Editor.Methods.SelectedValue = Method.Blank;
        Click(w.Editor.Commit);
        Check(vm.Fields[3].CandidateMark == "●" && !vm.Fields[3].OrangeMark && vm.Fields[3].MaskConfirmed, "Caution turns green");
        Click(w.Update);
        await render();
        bNode.Selected = true;
        w.Folders.Tree.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w),
            Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        await render();
        Check(vm.Ready && vm.Fields[1].Setting.Rule.Method == Method.Blank && dialogs.GroupPrompts == prompts + 1,
            "Offer selected group when there is no auto layout");
        var before = vm.Plan();
        Click(w.OpenAnother);
        Check(w.OpenAnother.ContextMenu!.IsOpen && w.OpenAnother.ContextMenu.PlacementTarget == w.OpenAnother, "Open icon menu");
        OpenFromMenu(w, folder: true);
        await render();
        Check(vm.Plan().SequenceEqual(before), "Folder selection preserves CSV");
        var activeRoot = w.Folders.Root;
        dialogs.CancelChooser = true;
        Click(w.Folders.Browse);
        OpenFromMenu(w);
        Check(w.Folders.Root == activeRoot && vm.Plan().SequenceEqual(before), "Cancelling either picker preserves the document and folder");
        dialogs.CancelChooser = false;
        dialogs.Path = child;
        Click(w.Folders.Browse);
        await render();
        Check(w.Folders.Root?.Item?.FullPath == child && vm.Plan().SequenceEqual(before), "Change folders from pane icon");
        Click(w.Folders.Refresh);
        await render();
        Click(w.Folders.ClosePane);
        await render();
        Check(!w.FolderSplitter.IsVisible && w.FolderColumn.ActualWidth == 0, "Closed pane reclaims all space");
        Check(!w.Folders.IsVisible && w.Folders.Root == null && vm.Ready, "Close folder without closing CSV");

        var review = new GroupReviewWindow(w.CurrentGroup!.Review(vm.Data!.Headers));
        await ShowReview(review, "group-review", render);
        Check(review.Choices.Items.Count == 3 && review.Message.Text.Contains("2 列は「保持」"), "Review shows kept count");
        review.Close();
        var resolve = new GroupReviewWindow(new GroupConflict("氏名",
            [new("変更前　辞書の設定", new(Method.Keep, new())), new("変更後　CSV 2 列目", new(Method.Blank, new()))]));
        await ShowReview(resolve, "group-conflict", render);
        Check(!resolve.Accept.IsEnabled && resolve.Choices.SelectedIndex < 0, "No implicit conflict choice");
        resolve.Choices.SelectedIndex = 1;
        Check(resolve.Accept.IsEnabled, "Conflict can be resolved explicitly");
        resolve.Close();

        dialogs.Path = Path.Combine(folder, "項目のみ.csv");
        File.WriteAllText(dialogs.Path, "商品区分\n");
        OpenFromMenu(w);
        await render();
        Check(vm.SampleNumber == 0 && !w.FirstSample.IsEnabled && !w.LastSample.IsEnabled && w.SaveNew.IsEnabled &&
            !w.Run.IsEnabled && dialogs.GroupPrompts == prompts + 1, "No rows or matches; allow completely unset layout");
        dialogs.Name = "未着手";
        Click(w.SaveNew);
        await render();
        Check(!vm.Ready && vm.Active?.Columns.Single().Method == Method.Unset, "Save all unset through the UI");
        Check(!File.ReadAllText(new SettingsProfile(root).ConfigPath).Contains("営業データ"), "No saved folder path");

        // A stale selection must not silently apply rules from a newer file or the old cache.
        var selected = w.CurrentGroup!;
        var modified = selected.Merge([new("注文ID", new(Method.Blank, new()), Origin.Manual)], _ => 1)!;
        files.Save(modified, selected);
        dialogs.Path = b;
        OpenFromMenu(w);
        await render();
        Check(w.CurrentGroup == null && vm.Pending == 3 && w.Status.Text.Contains("選択し直して"), "Stale group protection");
        Click(w.ReloadGroups);
        await render();
        w.Groups.SelectedValue = modified.Name;
        await render();
        Check(w.CurrentGroup?.Entries.SequenceEqual(modified.Entries) == true && vm.Pending == 3, "Explicitly reload changed file");
        await VerifyLoad(w, vm, dialogs, root, render);
        await VerifyDictionaryPage(w, vm, dialogs, files, root, render);
        var reopened = new MainWindow(root, dialogs)
        {
            ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -12000, Top = -12000, Width = 960, Height = 610
        };
        reopened.Show();
        using var startTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (reopened.Busy.IsVisible) await Task.Delay(25, startTimeout.Token);
        Check(reopened.CurrentGroup == null && reopened.Groups.Items.Count == 2 && !reopened.Folders.IsVisible,
            "Restart lists groups without selecting one or restoring the CSV folder");
        reopened.Close();
    }

    private static void LeftClick(Border row)
    {
        row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
        row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
    }

    private static Border? FindHeader(DependencyObject root, FolderExplorer.Node node)
    {
        if (root is Border { ContextMenu: not null } row && row.DataContext == node) return row;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindHeader(VisualTreeHelper.GetChild(root, i), node) is { } child) return child;
        return null;
    }

    private static async Task ShowReview(Window window, string name, RenderView render)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.ShowActivated = false;
        window.Left = window.Top = -12000;
        window.Show();
        await render(name, window);
    }
}
