using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using StandardCsvAnonymize.App;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

internal static partial class Program
{
    private static async Task VerifyLayoutEditing(string root, RenderView render)
    {
        var profile = new SettingsProfile(Path.Combine(root, "layout-editor"));
        var folder = Path.Combine(profile.Folder, "shared");
        profile.Save(profile.Defaults with { LayoutFolder = folder, AutoApply = true });
        var store = new LayoutStore(folder);
        string[] headers = ["区分", "会員番号", "会員番号", "更新日", "備考"];
        var original = Mapping.Create("会員一覧", headers, [
            new(headers[0], new(Method.Keep, new()), Origin.Manual),
            new(headers[1], new(Method.FixedValue, new(Value: "ﾃｽﾄ"), "既存の理由"), Origin.Manual),
            new(headers[2], new(Method.Blank, new()), Origin.Candidate),
            new(headers[3], new(Method.RoundDate, new(DateUnit: DateUnit.Month)), Origin.Manual),
            new(headers[4], Rule.Unset, Origin.Manual)
        ]);
        var other = Mapping.Create("受注一覧", ["金額"], Mapping.Empty(["金額"]));
        store.Save(other);
        store.Save(original);
        Layout Current() => store.Read().Layouts.Single(l => l.Id == original.Id);
        string source = Path.Combine(profile.Folder, "会員一覧.csv");
        File.WriteAllText(source, string.Join(',', headers) + "\r\nA,001,002,2024/02/29,sample-only");
        var dialogs = new TestDialogs { Path = source };
        bool offline = false;
        var storage = new StorageAccess(path => path == folder && Volatile.Read(ref offline)
            ? StorageState.Disconnected : StorageState.Local);
        var w = new MainWindow(profile.Folder, dialogs, storage)
        {
            ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -12000, Top = -12000, Width = 1220, Height = 810
        };
        var vm = (Workspace)w.DataContext;
        var panel = w.LibraryPanel;
        var editor = panel.Editor;
        w.Show();
        await render(null, w);
        w.LibraryTab.IsChecked = true;
        panel.Find.Text = "会員";
        await render(null, w);
        Check(!vm.Loaded && !panel.UseButton.IsEnabled && panel.Columns.Items.Count == 5 &&
            panel.NameLabel.Text == original.Name && panel.EditHint.IsVisible, "Layouts are editable without a CSV");
        panel.Search.Text = "番号";
        panel.Columns.SelectedIndex = 1;
        await render(null, w);
        Check(panel.ColumnTitle.Text.StartsWith("3.") && panel.Approval.IsVisible && panel.EditForm.IsVisible &&
            !panel.Save.IsEnabled && !editor.CsvActions.IsVisible && !editor.CsvExample.IsVisible,
            "Locate the second duplicate by its original position after filtering");
        void KeyDown(UIElement target, Key key, RoutedEvent routed) => target.RaiseEvent(new KeyEventArgs(
            Keyboard.PrimaryDevice, PresentationSource.FromVisual(w), Environment.TickCount, key) { RoutedEvent = routed });
        KeyDown(panel.Columns, Key.F2, Keyboard.PreviewKeyDownEvent);
        editor.Methods.SelectedValue = Method.RegexReplace;
        editor.Pattern.Text = "(";
        Check(!panel.Save.IsEnabled && panel.Message.Text.Length > 0, "Reject invalid regex in layouts");
        editor.Pattern.Text = @"\d+";
        editor.Replacement.Text = "***";
        editor.Reason.Text = "番号の数字部分を伏せる";
        Check(panel.HasDraft && panel.Save.IsEnabled && panel.Find.IsReadOnly && panel.Search.IsReadOnly &&
            !panel.DeleteButton.IsEnabled && !panel.ExportButton.IsEnabled && !panel.RefreshButton.IsEnabled,
            "Protect layout drafts from list actions");
        await render("library-edit", w);
        double before = panel.EditorColumn.ActualWidth;
        panel.EditorSplitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        panel.EditorSplitter.RaiseEvent(new DragDeltaEventArgs(-65, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        panel.EditorSplitter.RaiseEvent(new DragCompletedEventArgs(-65, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        await render(null, w);
        Check(panel.EditorColumn.ActualWidth > before + 55, "Layout editor width can be adjusted");
        panel.EditorSplitter.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = Control.MouseDoubleClickEvent });
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        await render("library-edit-small", w);
        Check(panel.ReasonColumn.Visibility == Visibility.Collapsed && panel.Save.IsVisible &&
            panel.Save.TranslatePoint(new Point(panel.Save.ActualWidth, panel.Save.ActualHeight), panel).X <= panel.ActualWidth &&
            panel.DeleteButton.TranslatePoint(new Point(0, 0), panel).X >
            panel.ExportButton.TranslatePoint(new Point(panel.ExportButton.ActualWidth, 0), panel).X &&
            panel.Columns.Columns.Where(c => c.Visibility == Visibility.Visible).Sum(c => c.ActualWidth) <= panel.Columns.ActualWidth + 1,
            "Minimum window keeps actions and the narrow layout table usable");

        dialogs.Accept = false;
        panel.Columns.SelectedIndex = 0;
        w.DictionaryTab.IsChecked = true;
        Check(panel.Columns.SelectedIndex == 1 && w.LibraryTab.IsChecked == true && panel.IsVisible &&
            panel.HasDraft && editor.Replacement.Text == "***", "Reject a row or tab switch without losing input");
        w.Close();
        Check(w.IsVisible && dialogs.LastQuestion.Contains("レイアウト"), "Confirm unsaved layout before close");
        dialogs.Accept = true;
        Click(panel.Save);
        await render(null, w);
        var changed = Current();
        Check(!panel.HasDraft && !panel.Save.IsEnabled && panel.Find.Text == "会員" && panel.Search.Text == "番号" &&
            panel.Columns.SelectedIndex == 1 && changed.Columns[2].RequiresApproval == true &&
            changed.Columns[2].ToRule() == new Rule(Method.RegexReplace, new(Pattern: @"\d+", Replacement: "***"), "番号の数字部分を伏せる") &&
            changed.Columns[1] == original.Columns[1], "Save only the selected duplicate, retaining filters and approval");
        panel.Find.Clear();
        panel.Columns.SelectedIndex = 0;
        Click(panel.EditEntry);
        Check(editor.Fixed.Text == "ﾃｽﾄ", "Restore the existing half-width fixed value");
        editor.Reason.Text = "理由のみを編集";
        dialogs.Accept = false;
        panel.List.SelectedItem = panel.List.Items.Cast<LayoutView>().Single(v => v.Layout.Id == other.Id);
        Check(((LayoutView)panel.List.SelectedItem).Layout.Id == original.Id && panel.HasDraft &&
            editor.Reason.Text == "理由のみを編集", "Declining a different layout keeps the original selected");
        dialogs.Accept = true;
        panel.RequestSave();
        await render(null, w);
        Check(Current().Columns[1] == original.Columns[1] with { Reason = "理由のみを編集" },
            "Reason-only edits preserve legacy optional parameters");
        editor.Methods.SelectedValue = Method.Unset;
        Check(panel.Save.IsEnabled, "A layout can be reset to unset");
        KeyDown(editor.Methods, Key.Escape, Keyboard.KeyDownEvent);
        Check(!panel.HasDraft && editor.Methods.SelectedValue is Method.FixedValue, "Escape cancels the pending edit");

        panel.List.SelectedItem = panel.List.Items.Cast<LayoutView>().Single(v => v.Layout.Id == other.Id);
        panel.Columns.SelectedIndex = 0;
        await VerifyLayoutMethods(w, store, other.Id, render);
        panel.List.SelectedItem = panel.List.Items.Cast<LayoutView>().Single(v => v.Layout.Id == original.Id);
        panel.Search.Clear();
        panel.Columns.SelectedIndex = 4;
        KeyDown(panel.Columns, Key.Enter, Keyboard.PreviewKeyDownEvent);
        Check(editor.Methods.Items.Count == Enum.GetValues<Method>().Length, "Layouts have every masking method");
        string key = vm.Key.Reveal();
        editor.Methods.SelectedValue = Method.FixedValue;
        editor.Fixed.Text = key.ToLowerInvariant();
        Check(!panel.Save.IsEnabled && !panel.Message.Text.Contains(key), "Block keys in fixed values");
        editor.Methods.SelectedValue = Method.RegexReplace;
        editor.Pattern.Text = "x";
        editor.Replacement.Text = key;
        Check(!panel.Save.IsEnabled, "Block keys in replacements");
        editor.Methods.SelectedValue = Method.HmacSha256;
        editor.HmacEncoding.SelectedValue = HmacFormat.Letters;
        editor.HmacLength.Text = "65";
        Check(!panel.Save.IsEnabled && !editor.KeyDetails.IsVisible && editor.Secret.Text.Length == 0,
            "Check HMAC length without copying the key");
        editor.HmacLength.Text = "24";
        editor.Reason.Text = key;
        Check(!panel.Save.IsEnabled && !panel.Message.Text.Contains(key), "Block keys in reasons");
        editor.Reason.Text = "複数の一覧で照合する";
        w.Width = 1220;
        w.Height = 810;
        await render("library-edit-hmac", w);
        Click(panel.Save);
        await render(null, w);
        Click(panel.RefreshButton);
        await render(null, w);
        panel.Columns.SelectedIndex = 4;
        Check(editor.Methods.SelectedValue is Method.HmacSha256 && editor.HmacEncoding.SelectedValue is HmacFormat.Letters &&
            editor.HmacLength.Text == "24" && editor.Reason.Text == "複数の一覧で照合する" && !panel.HasDraft,
            "HMAC choices and reason survive disk reload");

        w.WorkTab.IsChecked = true;
        Click(w.OpenFirst);
        await render(null, w);
        Check(vm.Active?.Id == original.Id && vm.Candidates == 1 && vm.Fields[4].Setting.Rule == Current().Columns[4].ToRule(),
            "Edited layout loads on CSV open without approving a candidate");
        var beforeEdit = vm.Plan();
        w.Editor.Methods.SelectedValue = Method.FixedValue;
        w.Editor.Fixed.Text = "作業中";
        w.LibraryTab.IsChecked = true;
        panel.Columns.SelectedIndex = 2;
        editor.Methods.SelectedValue = Method.Unset;
        editor.Reason.Text = "再確認する";
        Click(panel.Save);
        await render(null, w);
        Check(vm.Active == null && vm.Dirty && !w.Update.IsEnabled && vm.Plan().SequenceEqual(beforeEdit) &&
            w.Editor.HasDraft && w.Editor.Fixed.Text == "作業中" && panel.UseButton.IsEnabled &&
            Current().Columns[2] == new Column(2, headers[2], Method.Unset, new(), null, "再確認する"),
            "Do not overwrite or discard the working CSV when saving an active layout");
        dialogs.Accept = false;
        Click(panel.UseButton);
        Check(w.LibraryTab.IsChecked == true && vm.Plan().SequenceEqual(beforeEdit), "CSV draft is protected on reapply");
        dialogs.Accept = true;
        Click(panel.UseButton);
        await render(null, w);
        Check(w.WorkTab.IsChecked == true && vm.Active?.Id == original.Id && vm.Fields[2].Setting.Rule.Method == Method.Unset &&
            vm.Fields[2].Setting.Rule.Reason == "再確認する" && vm.Pending == 1 && !w.Run.IsEnabled, "Apply the revision explicitly");
        string json = File.ReadAllText(Path.Combine(folder, $"{original.Id:N}.layout.json"));
        Check(!json.Contains(key, StringComparison.OrdinalIgnoreCase) && !json.Contains("sample-only") &&
            !json.Contains(Path.GetFileName(source)), "Saved layouts contain no sample data, filenames or session key");

        w.LibraryTab.IsChecked = true;
        panel.Columns.SelectedIndex = 2;
        editor.Methods.SelectedValue = Method.RoundNumber;
        editor.Digits.Text = "2";
        var baseline = Current();
        var concurrent = baseline.EditColumn(0, new(Method.Blank, new()));
        store.Save(concurrent, baseline);
        Click(panel.Save);
        await render(null, w);
        Check(panel.HasDraft && editor.Digits.Text == "2" && dialogs.LastNotification.Contains("再読み込み") &&
            Current().Columns.SequenceEqual(concurrent.Columns), "Concurrent edits cannot be overwritten");
        Click(panel.Cancel);
        Click(panel.RefreshButton);
        await render(null, w);
        panel.Columns.SelectedIndex = 0;
        Check(editor.Methods.SelectedValue is Method.Blank, "Reload shows the externally updated layout");
        editor.Methods.SelectedValue = Method.FixedValue;
        editor.Fixed.Text = "切断直前";
        var fallback = new LayoutStore(profile.Defaults.LayoutFolder);
        fallback.Save(concurrent);
        offline = true;
        Click(panel.Save);
        await render(null, w);
        Check(dialogs.LastNotification.Contains("既定フォルダー") && panel.HasDraft && !panel.Save.IsEnabled &&
            panel.Message.Text.Contains("保存先が変わりました") && editor.Fixed.Text == "切断直前",
            "Keep input visible when a share disconnects and never redirect the write");
        panel.RequestSave();
        Click(panel.Cancel);
        await render(null, w);
        Check(!panel.HasDraft && panel.List.IsEnabled && panel.List.Items.Count == 1 &&
            fallback.Read().Layouts.Single().Columns.SequenceEqual(concurrent.Columns) &&
            Current().Columns.SequenceEqual(concurrent.Columns), "Matching IDs in the fallback folder cannot redirect edits");
        w.Close();
    }

    private static async Task VerifyLayoutMethods(MainWindow w, LayoutStore store, Guid id, RenderView render)
    {
        var page = w.LibraryPanel;
        var form = page.Editor;
        Rule[] rules =
        [
            new(Method.Keep, new()),
            new(Method.Blank, new()),
            new(Method.FixedValue, new(Value: "ﾊﾝｶｸ", ReplaceEmpty: true)),
            new(Method.MaskCharacters, new("#")),
            new(Method.ReplaceDigits, new("9")),
            new(Method.Partial, new("*", Prefix: 1, Suffix: 2)),
            new(Method.FixedDate, new(Value: "2020/02/29", ReplaceEmpty: false)),
            new(Method.RegexReplace, new(Pattern: @"\d+", Replacement: "***")),
            new(Method.RoundDate, new(DateUnit: DateUnit.Year)),
            new(Method.TrimAddress, new(AddressLevel: AddressLevel.Municipality)),
            new(Method.RoundNumber, new(Digits: 2, Rounding: Rounding.Nearest)),
            new(Method.HmacSha256, new(Hmac: new(HmacFormat.Base64Url, 32))),
            Rule.Unset
        ];
        Check(rules.Select(r => r.Method).ToHashSet().SetEquals(Enum.GetValues<Method>()), "Cover every method in layout management");
        foreach (var rule in rules)
        {
            form.Methods.SelectedValue = rule.Method;
            var p = rule.Parameters;
            if (p.Character != null) form.Character.Text = p.Character;
            if (p.Value != null) form.Fixed.Text = p.Value;
            if (p.ReplaceEmpty != null) form.IncludeEmpty.IsChecked = p.ReplaceEmpty;
            if (p.Prefix != null) form.Prefix.Text = p.Prefix.ToString();
            if (p.Suffix != null) form.Suffix.Text = p.Suffix.ToString();
            if (p.Pattern != null) form.Pattern.Text = p.Pattern;
            if (p.Replacement != null) form.Replacement.Text = p.Replacement;
            if (p.DateUnit != null) form.DatePrecision.SelectedValue = p.DateUnit;
            if (p.AddressLevel != null) form.AddressPrecision.SelectedValue = p.AddressLevel;
            if (p.Digits != null) form.Digits.Text = p.Digits.ToString();
            if (p.Rounding != null) form.RoundMode.SelectedValue = p.Rounding;
            if (p.Hmac != null)
            {
                form.HmacEncoding.SelectedValue = p.Hmac.Format;
                form.HmacLength.Text = p.Hmac.Length.ToString();
            }
            Click(page.Save);
            await render(null, w);
            var persisted = store.Read().Layouts.Single(l => l.Id == id).Columns.Single().ToRule();
            Check(!page.HasDraft && page.Columns.SelectedIndex == 0 && persisted == rule && form.CurrentRule == rule,
                $"Save and reload layout method {rule.Method}");
        }
    }
}
