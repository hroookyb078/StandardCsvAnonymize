using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StandardCsvAnonymize.App;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

internal static partial class Program
{
    // At the default font the v0.8.2 toolbar and range strip took roughly
    // 73 DIPs together. No additional row may displace data, even at 704 DIPs.
    private static void CheckPreviewToolbar(PreviewView view)
    {
        var bar = view.FilterBar;
        var top = view.Tables.TranslatePoint(new Point(), view).Y;
        var right = bar.ClearFilters.TranslatePoint(new Point(bar.ClearFilters.ActualWidth, 0), view).X;
        Check(top <= 78 && bar.ActualHeight <= view.RowInput.MinHeight &&
            view.HeaderInput.ActualWidth >= 60 && right <= view.ActualWidth &&
            bar.OnlyPending.IsVisible && bar.OnlyPersonal.IsVisible && bar.OnlyMasked.IsVisible && bar.OnlyKept.IsVisible,
            $"Keep the filter inside the original navigation row ({top:F1}, {view.HeaderInput.ActualWidth:F1}, {right:F1}/{view.ActualWidth:F1})");
    }

    private static void CheckManagementToolbar(ColumnFilters filters, Button firstAction, Grid panes)
    {
        var corner = filters.SelectVisible.TranslatePoint(
            new Point(filters.SelectVisible.ActualWidth, filters.SelectVisible.ActualHeight), panes);
        Check(filters.IsVisible && filters.MethodFilter.IsVisible && filters.SelectVisible.IsVisible &&
            filters.ActualHeight <= firstAction.ActualHeight && corner.Y <= 0 &&
            corner.X < firstAction.TranslatePoint(new Point(), panes).X &&
            filters.OnlyKept.TranslatePoint(new Point(), panes).X > 0,
            "Fit controls between the page title and commands above the panes");
    }

    private static async Task VerifyBulkFeatures(string root, RenderView render)
    {
        var profile = new SettingsProfile(Path.Combine(root, "bulk-editing"));
        string folder = Path.Combine(profile.Folder, "shared");
        profile.Save(profile.Defaults with
        {
            LayoutFolder = folder, AutoApply = true, SampleSize = 1,
            PersonalItems = [new("識別", PersonalCategory.Direct, MatchMode.Partial)]
        });
        var layouts = new LayoutStore(folder);
        var groups = new GroupStore(folder);
        string[] headers = ["識別番号", "種類", "識別番号", "備考", "追加", "コード", "旧識別番号", "末尾"];
        Rule keep = new(Method.Keep, new()), blank = new(Method.Blank, new());
        Rule fixedRule = new(Method.FixedValue, new(Value: "置換"));
        var initial = Mapping.Create("一覧", headers, [
            new(headers[0], keep with { Reason = "そのまま" }, Origin.Manual),
            new(headers[1], keep, Origin.Manual),
            new(headers[2], blank with { Reason = "別の理由" }, Origin.Manual),
            new(headers[3], blank, Origin.Candidate),
            new(headers[4], Rule.Unset, Origin.New),
            new(headers[5], keep, Origin.Manual),
            new(headers[6], fixedRule, Origin.Manual),
            new(headers[7], fixedRule, Origin.Manual)
        ]);
        layouts.Save(initial);
        var dictionary = MaskingGroup.Create("共通") with
        {
            Entries = [
                new("識別", Method.Blank, new(), "先頭", HeaderMatch.Prefix),
                new("識別", Method.Keep, new(), "末尾", HeaderMatch.Suffix),
                new("識別", Method.Keep, new()),
                new("他", Method.Keep, new()),
                new("種類", Method.Blank, new())
            ]
        };
        groups.Save(dictionary);
        Layout SavedLayout() => layouts.Read().Layouts.Single();
        GroupEntry[] SavedEntries() => groups.Read(dictionary.Name).Entries;
        var source = Path.Combine(profile.Folder, "一覧.csv");
        using (var writer = File.CreateText(source))
        {
            writer.WriteLine(string.Join(',', headers));
            for (int i = 1; i <= 621; i++)
                writer.WriteLine(string.Join(',', Enumerable.Range(1, headers.Length).Select(n => $"R{i}-{n}")));
        }
        var dialogs = new TestDialogs { Path = source };
        var w = new MainWindow(profile.Folder, dialogs)
        {
            ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -12000, Top = -12000, Width = 1260, Height = 815
        };
        var vm = (Workspace)w.DataContext;
        dialogs.DisplayedHeaders = () => w.Fields.Items.Cast<FieldView>().Select(f => f.Setting.Header).ToArray();
        void KeyDown(UIElement target, Key key, RoutedEvent routed) => target.RaiseEvent(new KeyEventArgs(
            Keyboard.PrimaryDevice, PresentationSource.FromVisual(w), Environment.TickCount, key) { RoutedEvent = routed });
        const ModifierKeys both = ModifierKeys.Control | ModifierKeys.Shift;
        w.Show();
        await render(null, w);
        Click(w.OpenFirst);
        await render(null, w);
        var plan = vm.Plan();
        Check(vm.Active?.Id == initial.Id && vm.Pending == 2, "Restore the partial layout with pending approval");
        var preview = w.PreviewPanel;
        var filter = preview.FilterBar;
        var pos = preview.Position;
        w.OriginalTab.IsChecked = true;
        await render(null, w);
        CheckPreviewToolbar(preview);
        int fullRows = pos.Capacity;
        pos.ResizeColumn(6, 213);
        preview.Shortcut(Key.End);
        filter.OnlyPersonal.IsChecked = true;
        preview.HeaderInput.Text = "種類";
        await render(null, w);
        Check(pos.Columns == 3 && pos.Last == 621 && preview.Table.Displayed(621, 0) == "R621-1" &&
            preview.Table.Displayed(621, 1) == "R621-3" && preview.Table.Displayed(621, 2) == "R621-7" &&
            pos.Width(2) == 213 && !preview.Next.IsEnabled, "Candidate filter, projected widths and visible header search");
        filter.OnlyMasked.IsChecked = true;
        w.MaskedTab.IsChecked = true;
        await render("filtered-masked", w);
        CheckPreviewToolbar(preview);
        Check(pos.Capacity == fullRows && pos.Columns == 2 && preview.Table.Displayed(621, 1) == "置換" && preview.ColumnCount.Text.Contains("全列"),
            "Filter is shared by transformed data, with original method indices");
        w.CompareTab.IsChecked = true;
        preview.HeaderInput.Text = "識別";
        await render("filtered-compare", w);
        CheckPreviewToolbar(preview);
        Console.WriteLine($"1260x815: single={fullRows}, compare={pos.Capacity} rows per pane");
        Check(preview.Table.Displayed(621, 1) == "R621-7" && preview.Bottom.Displayed(621, 1) == "置換" &&
            preview.Next.IsEnabled && pos.Width(1) == 213, "Compare panes use the same projected row and column");
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        filter.OnlyKept.IsChecked = true;
        await render("filtered-compare-small", w);
        CheckPreviewToolbar(preview);
        int smallCompare = pos.Capacity;
        Check(smallCompare >= 2, "Keep both records in the minimum comparison");
        Check(pos.Columns == 3 && preview.Bottom.Displayed(621, 0) == "R621-1", "Union of kept and masked candidates");
        filter.OnlyKept.IsChecked = filter.OnlyMasked.IsChecked = false;
        filter.OnlyPending.IsChecked = true;
        await render("filtered-empty", w);
        Check(pos.Columns == 0 && !preview.Go.IsEnabled && !preview.Next.IsEnabled &&
            preview.Notice.IsVisible && preview.NoticeText.Text.Contains("列"), "No matches clears both panes");
        preview.Shortcut(Key.End);
        filter.OnlyPersonal.IsChecked = false;
        await render(null, w);
        Check(pos.Columns == 2 && preview.Table.Displayed(621, 0) == "R621-4" &&
            preview.Table.Displayed(621, 1) == "R621-5" && !preview.Notice.IsVisible, "Pending includes approval and unset");
        Click(filter.ClearFilters);
        await render(null, w);
        Check(pos.Columns == headers.Length && pos.Width(6) == 213 && vm.Plan().SequenceEqual(plan) && !vm.Dirty &&
            preview.HeaderInput.Text == "識別", "Restore the viewport without modifying the CSV plan or search");
        Check(pos.Capacity == smallCompare, "Clearing filters preserves the visible row count");
        filter.OnlyKept.IsChecked = true;
        w.OriginalTab.IsChecked = true;
        await render("filtered-original-small", w);
        CheckPreviewToolbar(preview);
        int smallRows = pos.Capacity;
        w.MaskedTab.IsChecked = true;
        await render(null, w);
        CheckPreviewToolbar(preview);
        Check(smallRows == pos.Capacity, "The two single-pane views have equal capacity");
        Console.WriteLine($"960x610: single={smallRows}, compare={smallCompare} rows per pane");

        w.LibraryTab.IsChecked = true;
        await render("layout-filters-small", w);
        CheckManagementToolbar(w.LibraryPanel.FilterBar, w.LibraryPanel.RefreshButton, w.LibraryPanel.Panes);
        w.Width = 1220;
        w.Height = 810;
        await render(null, w);
        var library = w.LibraryPanel;
        var grid = library.Columns;
        var edit = library.Editor;
        var bar = library.FilterBar;
        CheckManagementToolbar(bar, library.RefreshButton, library.Panes);
        library.Find.Text = "一";
        library.Search.Text = "識別";
        Check(library.Shortcut(Key.F, both) && library.Find.SelectedText == "一" &&
            library.Shortcut(Key.F, ModifierKeys.Control) && library.Search.SelectedText == "識別" &&
            !library.Shortcut(Key.A, ModifierKeys.Control), "Focus search shortcuts leave text selection intact");
        bar.OnlyPersonal.IsChecked = true;
        bar.MethodFilter.SelectedValue = Method.Keep;
        Check(grid.Items.Count == 1 && library.Shortcut(Key.L, both) && grid.Items.Count == headers.Length &&
            library.Search.Text == "" && library.Find.Text == "一", "Reset layout filters independently of name search");
        bar.OnlyPending.IsChecked = true;
        Check(grid.Items.Count == 2, "Pending layouts include unapproved items");
        bar.MethodFilter.SelectedValue = Method.Unset;
        Check(grid.Items.Count == 1, "Filter by unset method alone");
        Click(bar.ClearFilters);
        grid.SelectedItem = grid.Items[0];
        grid.SelectedItems.Add(grid.Items[2]);
        await render("layout-bulk-mixed", w);
        KeyDown(grid, Key.F2, Keyboard.PreviewKeyDownEvent);
        Check(edit.Methods.SelectedIndex == -1 && edit.MixedReasons.IsVisible && !library.HasDraft &&
            grid.SelectedItems.Count == 2, "Mixed methods and reasons are independent");
        edit.Methods.SelectedValue = Method.FixedValue;
        edit.Fixed.Text = "共通";
        Check(library.HasDraft && library.Save.IsEnabled && !bar.IsEnabled, "Protect a batch draft");
        dialogs.Accept = false;
        grid.SelectedItem = grid.Items[5];
        Check(grid.SelectedItems.Count == 2 && grid.SelectedItems.Contains(grid.Items[0]) &&
            grid.SelectedItems.Contains(grid.Items[2]) && edit.Fixed.Text == "共通", "Declining selection change restores all edits");
        Click(library.Save);
        Check(dialogs.LastQuestion.Contains("2 項目") && dialogs.LastQuestion.Contains("理由を維持") &&
            SavedLayout().Columns.SequenceEqual(initial.Columns), "Decline the batch before writing");
        await render("layout-bulk-edit", w);
        dialogs.Accept = true;
        library.RequestSave();
        await render(null, w);
        var saved = SavedLayout();
        Check(grid.SelectedItems.Count == 2 && !library.HasDraft && saved.Columns[0].Reason == "そのまま" &&
            saved.Columns[2].Reason == "別の理由" && saved.Columns[0].Parameters.Value == "共通" &&
            saved.Columns[2].Parameters.Value == "共通" && saved.Columns[1] == initial.Columns[1] &&
            vm.Plan().SequenceEqual(plan) && vm.Active == null && vm.Dirty, "Save only selected duplicate columns");
        bar.OnlyKept.IsChecked = true;
        Click(bar.SelectVisible);
        Check(grid.SelectedItems.Count == 2, "Select only displayed rows");
        Click(bar.SelectVisible);
        Check(grid.SelectedItems.Count == 0, "Clear a filtered selection");
        Click(bar.SelectVisible);
        edit.Methods.SelectedValue = Method.Blank;
        Click(library.Save);
        await render(null, w);
        Check(grid.Items.Count == 0 && !library.HasDraft && !library.Save.IsEnabled && library.NoEntries.IsVisible &&
            SavedLayout().Columns.Count(c => c.Method == Method.Keep) == 0, "Reapply filter after changing all displayed rows");
        Click(bar.ClearFilters);
        grid.SelectAll();
        edit.Methods.SelectedValue = Method.Keep;
        dialogs.Accept = false;
        Click(library.Save);
        Check(dialogs.LastQuestion.Contains("元の値"), "Confirm unmasking explicitly");
        KeyDown(edit, Key.Escape, Keyboard.KeyDownEvent);
        dialogs.Accept = true;
        Check(!library.HasDraft && grid.SelectedItems.Count == headers.Length, "Escape keeps selection and discards edits");

        w.DictionaryTab.IsChecked = true;
        w.DictionaryPanel.List.SelectedItem = dictionary.Name;
        await render(null, w);
        var panel = w.DictionaryPanel;
        var entries = panel.Entries;
        var editor = panel.EntryEditor;
        var filters = panel.FilterBar;
        CheckManagementToolbar(filters, panel.RefreshButton, panel.Panes);
        Check(panel.Shortcut(Key.N, ModifierKeys.Control), "Dictionary add shortcut");
        await render(null, w);
        Check(editor.Original == null && editor.Term.IsVisible,
            "Ctrl+N starts a dictionary entry");
        KeyDown(editor, Key.Escape, Keyboard.KeyDownEvent);
        filters.OnlyPersonal.IsChecked = true;
        filters.OnlyKept.IsChecked = true;
        Check(!filters.OnlyPending.IsVisible && entries.Items.Count == 2, "Dictionary candidate and kept filters");
        filters.MethodFilter.SelectedValue = Method.Blank;
        Check(entries.Items.Count == 0 && panel.NoEntries.IsVisible, "Method further narrows the results");
        filters.OnlyKept.IsChecked = false;
        Check(entries.Items.Count == 1 && panel.Shortcut(Key.L, both) && entries.Items.Count == 5, "Reset dictionary filters");
        panel.Search.Text = "識別";
        Click(filters.SelectVisible);
        await render("dictionary-bulk-mixed", w);
        KeyDown(entries, Key.Enter, Keyboard.PreviewKeyDownEvent);
        Check(entries.SelectedItems.Count == 3 && panel.SelectedEntry == null && panel.RemoveEntry.IsEnabled && editor.BatchCondition.IsVisible &&
            editor.IsBatch && !editor.ConditionFields.IsVisible && !editor.TryPanel.IsVisible &&
            editor.Editor.Methods.SelectedIndex == -1 && !editor.HasDraft, "Batch permits removal and match editing, with single-entry tools hidden");
        editor.Editor.Reason.Text = "確認済み";
        Check(editor.Save.IsEnabled && !filters.IsEnabled, "Allow reason-only on mixed processing methods");
        dialogs.Accept = false;
        Click(panel.RefreshButton);
        Check(panel.HasDraft && editor.Editor.Reason.Text == "確認済み" && dialogs.LastQuestion.Contains("破棄"),
            "Declining dictionary reload preserves a batch draft");
        entries.SelectedItem = entries.Items[1];
        Check(entries.SelectedItems.Count == 3 && editor.Editor.Reason.Text == "確認済み", "Retain filtered batch after refusal");
        Click(editor.Save);
        Check(SavedEntries().SequenceEqual(dictionary.Entries) && dialogs.LastQuestion.Contains("処理を維持"), "Cancel dictionary batch");
        dialogs.Accept = true;
        Click(editor.Save);
        await render(null, w);
        var changed = SavedEntries();
        Check(entries.SelectedItems.Count == 3 && editor.IsBatch && changed.Take(3).SequenceEqual(
            dictionary.Entries.Take(3).Select(e => e with { Reason = "確認済み" })) &&
            changed.Skip(3).SequenceEqual(dictionary.Entries.Skip(3)), "Keep same-named conditions and all mixed methods");
        entries.SelectedItems.Remove(entries.Items[1]);
        editor.Editor.Methods.SelectedValue = Method.HmacSha256;
        editor.Editor.HmacEncoding.SelectedValue = HmacFormat.Digits;
        editor.Editor.HmacLength.Text = "10";
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        await render("dictionary-bulk-small", w);
        CheckManagementToolbar(filters, panel.RefreshButton, panel.Panes);
        Check(editor.Save.IsEnabled && !editor.Editor.KeyDetails.IsVisible && editor.Editor.Secret.Text.Length == 0 &&
            filters.ClearFilters.TranslatePoint(new Point(filters.ClearFilters.ActualWidth, 0), panel).X < panel.ActualWidth,
            "HMAC batch uses no key in the editor");
        editor.RequestSave();
        await render(null, w);
        var masked = SavedEntries();
        Check(entries.SelectedItems.Count == 2 && masked[1] == changed[1] && masked[0].Match == HeaderMatch.Prefix &&
            masked[2].Match == HeaderMatch.Exact && masked[0].Parameters.Hmac == new HmacOutput(HmacFormat.Digits, 10) &&
            masked[2].Parameters == masked[0].Parameters && masked.All(e => e.Reason != vm.Key.Reveal()),
            "Commit a non-contiguous selection with shared method options");
        filters.OnlyMasked.IsChecked = true;
        filters.MethodFilter.SelectedValue = Method.HmacSha256;
        entries.SelectAll();
        editor.Editor.Methods.SelectedValue = Method.Keep;
        Click(editor.Save);
        await render(null, w);
        Check(entries.Items.Count == 0 && !panel.HasDraft && panel.NoEntries.IsVisible && vm.Plan().SequenceEqual(plan),
            "A method change refreshes the dictionary without overwriting open CSV settings");
        w.WorkTab.IsChecked = true;
        w.FieldsTab.IsChecked = true;
        await render("dictionary-toolbar-small", w);
        CheckWorkspaceLayout(w);
        w.Width = 1260;
        w.Height = 815;
        await render("dictionary-toolbar", w);
        CheckWorkspaceLayout(w);
        Check(w.SaveGroupOptions.IsEnabled && w.SaveGroup.IsEnabled && w.ApplyGroup.IsEnabled &&
            w.CurrentGroup?.Name == dictionary.Name, "CSV toolbar uses the dictionary selected in management");
        int conflicts = dialogs.Conflicts;
        void SaveMasked() => w.SaveMaskedOnly.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        dialogs.Accept = false;
        SaveMasked();
        await render(null, w);
        Check(dialogs.LastQuestion.Contains("保持は除外") && SavedEntries().Length == 5, "Review the masked-only scope before saving");
        dialogs.Accept = true;
        SaveMasked();
        await render(null, w);
        var updated = SavedEntries();
        Check(updated.Length == 8 && updated.Single(e => e.Header == "種類").Method == Method.Blank &&
            updated.Single(e => e.Header == "識別番号").Method == Method.Blank &&
            updated.All(e => e.Header is not ("備考" or "追加" or "コード")) &&
            dialogs.Conflicts == conflicts + 2 && vm.Dirty && vm.Plan().SequenceEqual(plan),
            "Keep and pending rows are omitted, an existing keep pattern can be overridden, and open CSV stays dirty");
        SaveMasked();
        await render(null, w);
        Check(SavedEntries().SequenceEqual(updated) && dialogs.Conflicts == conflicts + 2, "Masked-only update is idempotent");
        w.Groups.SelectedIndex = 0;
        await render(null, w);
        dialogs.Path = Path.Combine(profile.Folder, "別.csv");
        File.WriteAllText(dialogs.Path, "別項目,別列\n1,2");
        OpenFromMenu(w);
        await render(null, w);
        w.OriginalTab.IsChecked = true;
        await render(null, w);
        Check(pos.Columns == 2 && filter.Value == default && preview.HeaderInput.Text == "" &&
            preview.Table.Displayed(1, 1) == "2", "A new CSV clears previous data, filters and search");
        w.FieldsTab.IsChecked = true;
        w.Fields.SelectAll();
        w.Editor.Methods.SelectedValue = Method.Keep;
        Click(w.Editor.Commit);
        w.Groups.SelectedValue = dictionary.Name;
        await render(null, w);
        var before = groups.Read(dictionary.Name);
        SaveMasked();
        await render(null, w);
        Check(vm.Dirty && w.Status.Text.Contains("マスキング列がありません") &&
            groups.Read(dictionary.Name).SavedAt == before.SavedAt, "All kept: leave the file and pending work untouched");

        w.DictionaryTab.IsChecked = true;
        await render(null, w);
        entries.SelectAll();
        editor.Editor.Methods.SelectedValue = Method.FixedValue;
        editor.Editor.Fixed.Text = vm.Key.Reveal();
        Check(!editor.Save.IsEnabled && !editor.Message.Text.Contains(vm.Key.Reveal()), "Reject session keys in a batch");
        editor.Editor.Fixed.Text = "一時入力";
        var external = before.SaveEntry(new("別の編集", Method.Blank, new()));
        groups.Save(external, before);
        Click(editor.Save);
        await render(null, w);
        Check(panel.HasDraft && entries.SelectedItems.Count == before.Entries.Length &&
            editor.Editor.Fixed.Text == "一時入力" && SavedEntries().SequenceEqual(external.Entries),
            "Concurrent edit leaves the whole dictionary draft intact without overwriting new entries");
        KeyDown(editor, Key.Escape, Keyboard.KeyDownEvent);

        w.LibraryTab.IsChecked = true;
        await render(null, w);
        grid.SelectAll();
        edit.Methods.SelectedValue = Method.FixedValue;
        edit.Fixed.Text = "入力中";
        var oldLayout = SavedLayout();
        var externalLayout = oldLayout.EditColumn(1, fixedRule);
        layouts.Save(externalLayout, oldLayout);
        Click(library.Save);
        await render(null, w);
        Check(library.HasDraft && grid.SelectedItems.Count == headers.Length && edit.Fixed.Text == "入力中" &&
            SavedLayout().Columns.SequenceEqual(externalLayout.Columns), "Concurrent change prevents partial layout updates");
        Click(library.Cancel);
        w.Close();
        Console.WriteLine("Filter and batch scenarios passed.");
    }
}
