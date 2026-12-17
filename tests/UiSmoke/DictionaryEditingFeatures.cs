using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using StandardCsvAnonymize.App;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

internal static partial class Program
{
    private static async Task VerifyDictionaryEditing(string root, RenderView render)
    {
        var profile = new SettingsProfile(Path.Combine(root, "dictionary-editor"));
        var folder = Path.Combine(profile.Folder, "shared");
        profile.Save(profile.Defaults with { LayoutFolder = folder });
        var store = new GroupStore(folder);
        var source = Path.Combine(profile.Folder, "注文一覧.csv");
        File.WriteAllText(source, "番号,注文番号,会員番号,旧番号控\r\n001,PO001,M0001,M0000");
        var dialogs = new TestDialogs { Path = source, Name = "注文データ" };
        bool offline = false;
        var storage = new StorageAccess(path => path == folder && Volatile.Read(ref offline)
            ? StorageState.Disconnected : StorageState.Local);
        var w = new MainWindow(profile.Folder, dialogs, storage)
        {
            ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -12000, Top = -12000, Width = 1220, Height = 810
        };
        var vm = (Workspace)w.DataContext;
        var panel = w.DictionaryPanel;
        dialogs.DisplayedHeaders = () => w.Fields.Items.Cast<FieldView>().Select(f => f.Setting.Header).ToArray();
        w.Show();
        await render(null, w);
        w.DictionaryTab.IsChecked = true;
        Click(panel.NewGroup);
        await render(null, w);
        Check(!vm.Loaded && panel.AddEntry.IsEnabled && panel.NoEntries.IsVisible && !panel.EditEntry.IsEnabled,
            "Start a dictionary without a CSV");

        int step = 0;
        async Task Edit(Action open, Func<DictionaryEntryEditor, Task> exercise)
        {
            step++;
            open();
            await render(null, w);
            Check(panel.EntryEditor.IsVisible && panel.Entries.IsVisible && panel.List.IsVisible,
                $"Show list, entries and inline editor together (step {step}, index {panel.Entries.SelectedIndex})");
            await exercise(panel.EntryEditor);
            await render(null, w);
        }

        async Task Run(DictionaryEntryEditor editor, Button button, bool saves = true)
        {
            Click(button);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            if (button == editor.TryMatch)
                while (editor.Result.Text.Length == 0) await Task.Delay(15, timeout.Token);
            await render(null, w);
            if (button == editor.Save) Check(editor.HasDraft != saves, "Only a successful save commits the draft");
        }

        void Add() => Click(panel.AddEntry);
        void EditRow() => Click(panel.EditEntry);
        void EditKey(Key key) => panel.Entries.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(w), Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

        await Edit(Add, async dialog =>
        {
            Check(dialog.MatchChoice.SelectedValue is HeaderMatch.Exact && dialog.MatchChoice.Items.Count == 4 &&
                !dialog.Save.IsEnabled && !dialog.Editor.CsvActions.IsVisible, "Default to exact matching and require a valid rule");
            dialog.Term.Text = "番号";
            dialog.MatchChoice.SelectedValue = HeaderMatch.Suffix;
            dialog.Editor.Methods.SelectedValue = Method.HmacSha256;
            Check(!dialog.Editor.KeyDetails.IsVisible && dialog.Editor.Secret.Text == "" && !dialog.Editor.HmacExample.IsVisible,
                "Dictionary editor never populates or displays secret and CSV data");
            dialog.Editor.HmacEncoding.SelectedValue = HmacFormat.Digits;
            dialog.Editor.HmacLength.Text = "0";
            Check(!dialog.Save.IsEnabled && dialog.Message.Text.Contains("1～64"), "Reject invalid HMAC options");
            dialog.Editor.HmacLength.Text = "12";
            dialog.Editor.Reason.Text = vm.Key.Reveal();
            Check(!dialog.Save.IsEnabled && !dialog.Message.Text.Contains(vm.Key.Reveal()), "Reject the key without echoing it");
            dialog.Editor.Reason.Text = "別ファイルとの照合に使用";
            dialog.Example.Text = "会員番号";
            await Run(dialog, dialog.TryMatch, false);
            Check(dialog.Result.Text.Contains("この項目") && dialog.Result.Text.Contains("後方一致"), "Try a suffix rule before saving");
            await render("dictionary-add", w);
            await Run(dialog, dialog.Save);
        });
        Check(panel.SelectedEntry?.Parameters.Hmac == new HmacOutput(HmacFormat.Digits, 12) &&
            store.Read(dialogs.Name).Entries.Single().Match == HeaderMatch.Suffix, "Add a working HMAC condition");
        await Edit(Add, async dialog =>
        {
            dialog.Term.Text = "番号";
            dialog.MatchChoice.SelectedValue = HeaderMatch.Suffix;
            dialog.Editor.Methods.SelectedValue = Method.Keep;
            Check(!dialog.Save.IsEnabled && dialog.Message.Text.Contains("登録済み"), "Block duplicate text and method");
            dialog.MatchChoice.SelectedValue = HeaderMatch.Exact;
            Check(dialog.Save.IsEnabled && dialog.Message.Text.Contains("保持"), "Same text with a different match method");
            await Run(dialog, dialog.Save);
        });
        await Edit(Add, async dialog =>
        {
            dialog.Term.Text = "発注";
            dialog.MatchChoice.SelectedValue = HeaderMatch.Contains;
            dialog.Editor.Methods.SelectedValue = Method.FixedValue;
            dialog.Editor.Fixed.Text = vm.Key.Reveal();
            Check(!dialog.Save.IsEnabled, "Do not persist the current secret as a fixed value");
            dialog.Editor.Fixed.Text = "ﾃｽﾄ";
            dialog.Editor.Reason.Text = "外部共有用";
            await Run(dialog, dialog.Save);
        });
        panel.Search.Text = "発注";
        panel.Entries.SelectedIndex = 0;
        await Edit(() => EditKey(Key.F2), async dialog =>
        {
            Check(dialog.Term.Text == "発注" && dialog.Editor.Fixed.Text == "ﾃｽﾄ" &&
                dialog.Editor.Reason.Text == "外部共有用" && !dialog.Save.IsEnabled, "F2 loads the filtered entry");
            dialog.Term.Text = "注文";
            dialog.MatchChoice.SelectedValue = HeaderMatch.Prefix;
            dialog.Editor.Methods.SelectedValue = Method.RegexReplace;
            dialog.Editor.Pattern.Text = "(";
            Check(!dialog.Save.IsEnabled, "Block invalid regex in dictionary");
            dialog.Editor.Pattern.Text = @"\d+";
            dialog.Editor.Replacement.Text = "***";
            dialog.Example.Text = "注文番号";
            await Run(dialog, dialog.TryMatch, false);
            Check(dialog.Result.Text.Contains("前方一致") && dialog.Result.Text.Contains("正規表現置換"),
                "Prefix beats suffix in preview");
            await render("dictionary-edit", w);
            await VerifyDictionaryWidths(w, render);
            dialogs.Accept = false;
            w.WorkTab.IsChecked = true;
            Check(w.DictionaryTab.IsChecked == true && panel.IsVisible && dialog.HasDraft && dialog.Term.Text == "注文",
                "Cancel navigation protects a changed dictionary entry");
            w.Groups.SelectedIndex = 0;
            Check(w.CurrentGroup?.Name == dialogs.Name && (string)w.Groups.SelectedValue == dialogs.Name &&
                dialog.Term.Text == "注文", "Declining a dictionary switch preserves the entry");
            w.Close();
            Check(w.IsVisible && dialogs.LastQuestion.Contains("辞書項目"), "Warn about the dictionary draft when closing");
            dialogs.Accept = true;
            await Run(dialog, dialog.Save);
        });
        Check(panel.Search.Text.Length == 0 && panel.SelectedEntry?.Header == "注文" &&
            panel.SelectedEntry?.Reason == "外部共有用", "Reveal and select renamed entry after editing");
        await Edit(Add, async dialog =>
        {
            dialog.Term.Text = "番号";
            dialog.MatchChoice.SelectedValue = HeaderMatch.Contains;
            dialog.Editor.Methods.SelectedValue = Method.Blank;
            dialog.Example.Text = "注文番号";
            await Run(dialog, dialog.TryMatch, false);
            Check(dialog.Result.Text.Contains("別の項目") && dialog.Result.Text.Contains("前方一致"),
                "Tell the user when a higher-priority entry wins");
            dialog.Example.Text = "請求額";
            await Run(dialog, dialog.TryMatch, false);
            Check(dialog.Result.Text.Contains("ありません"), "No sample header match");
            await Run(dialog, dialog.Save);
        });
        var persisted = store.Read(dialogs.Name);
        string json = File.ReadAllText(Path.Combine(folder, dialogs.Name + GroupStore.Extension));
        Check(persisted.Entries.Length == 4 && !json.Contains(vm.Key.Reveal()) &&
            !json.Contains("会員番号") && !json.Contains("注文番号") && !json.Contains("請求額"),
            "Preview inputs and key are not persisted");
        await render("dictionary-modes", w);
        panel.Find.Text = "非該当";
        Check(!panel.Details.IsVisible && !panel.EntryEditor.IsVisible, "Filtering out a dictionary hides its entries");
        panel.Find.Clear();
        panel.Entries.SelectedIndex = 3;
        Check(panel.EntryEditor.IsVisible && panel.EntryEditor.Original == panel.SelectedEntry,
            "Selecting the same entry after clearing the dictionary filter opens the editor");
        await Edit(() => EditKey(Key.Enter), dialog =>
        {
            dialog.Editor.Methods.SelectedValue = Method.RoundNumber;
            dialog.Editor.Digits.Text = "2";
            dialogs.Accept = false;
            panel.Entries.SelectedIndex = 0;
            Check(panel.SelectedEntry?.Match == HeaderMatch.Contains && dialog.Editor.Digits.Text == "2" && dialog.HasDraft,
                "Declining selection change preserves the original row and draft");
            Check(!panel.RemoveEntry.IsEnabled && !panel.ExportButton.IsEnabled && !panel.NewGroup.IsEnabled,
                "Protect drafts from management operations");
            dialogs.Accept = true;
            dialog.Editor.Digits.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(w), Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
            Check(!dialog.HasDraft && dialog.Editor.Methods.SelectedValue is Method.Blank,
                "Escape in the editor restores the selected entry");
            return Task.CompletedTask;
        });
        Check(persisted.Entries.SequenceEqual(store.Read(dialogs.Name).Entries), "Cancel discards edits");
        Click(panel.WorkButton);
        Click(w.OpenFirst);
        await render(null, w);
        Check(dialogs.LastReview?.Summary == new GroupMatch(4, 1, 0) && vm.Ready && !vm.Dirty &&
            vm.Fields.Select(f => f.Setting.Rule.Method).SequenceEqual([Method.Keep, Method.RegexReplace, Method.HmacSha256, Method.Blank]) &&
            vm.Fields[1].After == "PO***" && vm.Fields[2].After.Length == 12, "Automatic review applies all four match kinds");
        var review = new GroupReviewWindow(dialogs.LastReview!);
        await ShowReview(review, "dictionary-review", render);
        Check(review.Choices.Items.Count == 4, "Show actual winners once each");
        review.Close();
        var original = vm.Plan();
        w.DictionaryTab.IsChecked = true;
        panel.Entries.SelectedIndex = 0;
        await Edit(EditRow, async dialog =>
        {
            Check(dialog.Editor.HmacLength.Text == "12" && dialog.Editor.HmacEncoding.SelectedValue is HmacFormat.Digits &&
                dialog.Editor.Secret.Text.Length == 0, "Restore dictionary HMAC options without a secret");
            dialog.Editor.HmacLength.Text = "15";
            await Run(dialog, dialog.Save);
        });
        Check(vm.Dirty && original.SequenceEqual(vm.Plan()), "Changing a used pattern preserves CSV and protects unsaved work");
        Click(panel.WorkButton);
        Click(w.ApplyGroup);
        await render(null, w);
        Check(dialogs.Conflicts == 1 && vm.Fields[2].After.Length == 15, "Manual reapplication reviews the changed pattern");
        Click(w.SaveGroup);
        await render(null, w);
        Check(!vm.Dirty && store.Read(dialogs.Name).Entries.Length == 4, "No exact shadow after applying unchanged patterns");
        w.DictionaryTab.IsChecked = true;
        panel.Search.Text = "番号";
        panel.Entries.SelectedIndex = 1;
        Check(panel.SelectedEntry?.Match == HeaderMatch.Exact, "Select one of several rules with the same text");
        Click(panel.RemoveEntry);
        await render(null, w);
        var remaining = store.Read(dialogs.Name);
        Check(remaining.Entries.Length == 3 && remaining.Entries.Count(e => e.Header == "番号") == 2 &&
            remaining.Entries.All(e => e.Match != HeaderMatch.Exact) && vm.Dirty, "Remove only the selected condition");

        panel.Entries.SelectedIndex = 0;
        await Edit(EditRow, async dialog =>
        {
            var other = remaining.SaveEntry(new("備考", Method.Blank, new()));
            store.Save(other, remaining);
            dialog.Term.Text = "変更中";
            await Run(dialog, dialog.Save, false);
            Check(dialogs.LastNotification.Contains("別の操作") && dialog.Term.Text == "変更中" && dialog.Save.IsEnabled,
                "Do not lose draft or overwrite an externally changed file");
            Click(dialog.Cancel);
        });
        Check(store.Read(dialogs.Name).Entries[^1].Header == "備考", "Keep concurrent update");
        await Edit(Add, async dialog =>
        {
            dialog.Term.Text = "未登録";
            dialog.Editor.Methods.SelectedValue = Method.Blank;
            offline = true;
            await Run(dialog, dialog.Save, false);
            Check(dialogs.LastNotification.Contains("既定フォルダー") && dialog.Term.Text == "未登録", "Offline save preserves the draft");
            await Run(dialog, dialog.Save, false);
            Check(dialog.Message.Text.Contains("保存先が変わりました"), "Never redirect the draft to the fallback library");
            Click(dialog.Cancel);
        });
        Check(w.CurrentGroup == null && new GroupStore(profile.Defaults.LayoutFolder).Names().Length == 0 &&
            store.Read(dialogs.Name).Entries.All(e => e.Header != "未登録"), "No files written on fallback");
        w.Close();
    }

    private static async Task VerifyDictionaryWidths(MainWindow w, RenderView render)
    {
        var panel = w.DictionaryPanel;
        double left = panel.NamesColumn.ActualWidth;
        double right = panel.EditorColumn.ActualWidth;
        Check(left is >= 140 and <= 165 && panel.NamesSplitter.Focusable && panel.EditorSplitter.Focusable,
            "Start with a compact dictionary list and two focusable splitters");
        static void Drag(GridSplitter splitter, int delta)
        {
            splitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            splitter.RaiseEvent(new DragDeltaEventArgs(delta, 0) { RoutedEvent = Thumb.DragDeltaEvent });
            splitter.RaiseEvent(new DragCompletedEventArgs(delta, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        }
        void KeyResize(GridSplitter splitter, Key key) => splitter.RaiseEvent(new KeyEventArgs(
            Keyboard.PrimaryDevice, PresentationSource.FromVisual(w), Environment.TickCount, key)
            { RoutedEvent = Keyboard.KeyDownEvent });
        Drag(panel.NamesSplitter, 54);
        await render(null, w);
        Check(panel.NamesColumn.ActualWidth > left + 50 && Math.Abs(panel.EditorColumn.ActualWidth - right) < 2,
            "Left splitter moves independently");
        Drag(panel.EditorSplitter, -80);
        await render("dictionary-widths", w);
        Check(panel.EditorColumn.ActualWidth > right + 75, "Right splitter widens editor");
        double movedLeft = panel.NamesColumn.ActualWidth;
        double movedRight = panel.EditorColumn.ActualWidth;
        panel.NamesSplitter.Focus();
        KeyResize(panel.NamesSplitter, Key.Left);
        await render(null, w);
        Check(Math.Abs(panel.NamesColumn.ActualWidth - (movedLeft - 12)) < 2,
            $"Left arrow adjusts the list by 12: {movedLeft} to {panel.NamesColumn.ActualWidth}");
        panel.EditorSplitter.Focus();
        KeyResize(panel.EditorSplitter, Key.Right);
        await render(null, w);
        Check(Math.Abs(panel.EditorColumn.ActualWidth - (movedRight - 12)) < 2 &&
            Math.Abs(panel.NamesColumn.ActualWidth - (movedLeft - 12)) < 2,
            $"Right arrow adjusts only the editor by 12: {movedRight} to {panel.EditorColumn.ActualWidth}");
        double adjusted = panel.EditorColumn.ActualWidth;
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        await render("dictionary-edit-small", w);
        Check(panel.NamesColumn.ActualWidth >= panel.NamesColumn.MinWidth &&
            panel.EditorColumn.ActualWidth >= panel.EditorColumn.MinWidth &&
            panel.RulesColumn.ActualWidth >= panel.RulesColumn.MinWidth &&
            panel.EntryEditor.Save.IsVisible && panel.EntryEditor.Cancel.IsVisible &&
            panel.EntryEditor.Save.TranslatePoint(new Point(panel.EntryEditor.Save.ActualWidth,
                panel.EntryEditor.Save.ActualHeight), panel).X <= panel.ActualWidth &&
            panel.ReasonColumn.Visibility == Visibility.Collapsed,
            "Minimum size keeps editor actions accessible without hiding the table");
        var inline = panel.EntryEditor;
        inline.Scroll.ScrollToTop();
        await render(null, w);
        inline.Editor.Hint.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
            { RoutedEvent = Mouse.MouseWheelEvent });
        await render(null, w);
        Check(inline.Scroll.VerticalOffset > 0, "Mouse wheel over rule parameters scrolls the whole editor");
        double visibleWidth = panel.Entries.Columns.Where(c => c.Visibility == Visibility.Visible).Sum(c => c.ActualWidth);
        Check(visibleWidth >= panel.Entries.ActualWidth - 23,
            $"The narrow table uses all available space: {visibleWidth} of {panel.Entries.ActualWidth}");
        w.Width = 1220;
        w.Height = 810;
        await render(null, w);
        Check(Math.Abs(panel.EditorColumn.ActualWidth - adjusted) < 2, "Resizing restores the chosen proportions");
        Drag(panel.NamesSplitter, 2000);
        await render(null, w);
        Check(Math.Abs(panel.RulesColumn.ActualWidth - panel.RulesColumn.MinWidth) < 2 &&
            panel.DeleteButton.TranslatePoint(new Point(0, 0), panel).X >
            panel.ExportButton.TranslatePoint(new Point(panel.ExportButton.ActualWidth, 0), panel).X,
            "Widening the list stops before management commands overlap");
        Drag(panel.EditorSplitter, 2000);
        await render(null, w);
        Check(Math.Abs(panel.EditorColumn.ActualWidth - panel.EditorColumn.MinWidth) < 2 &&
            inline.Term.ActualWidth > 90 && inline.Save.ActualWidth > 105,
            "Narrowing the editor keeps its fields and actions usable");
        panel.EditorSplitter.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = Control.MouseDoubleClickEvent });
        await render(null, w);
        Check(panel.ReasonColumn.Visibility == Visibility.Visible &&
            Math.Abs(panel.NamesColumn.ActualWidth - left) < 2 && Math.Abs(panel.EditorColumn.ActualWidth - right) < 2 &&
            panel.EntryEditor.HasDraft, "Double click restores default widths without losing edits");
    }
}
