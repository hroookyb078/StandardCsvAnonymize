using System.Windows;
using System.Windows.Threading;
using StandardCsvAnonymize.App;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

internal static partial class Program
{
    private static async Task VerifyReasonEditor(MainWindow w, Workspace vm, TestDialogs dialogs, string folder, RenderView render)
    {
        var editor = w.Editor;
        const string first = "検証には名称が不要なため\r\n元の値を削除する";
        const string second = "集計区分を残す";
        editor.Reason.Text = first;
        Check(editor.Commit.Content.ToString() == "理由のみ反映" && !w.SaveNew.IsEnabled, "Separate pending reason edit");
        Click(editor.Commit);
        Check(vm.Pending == 3 && vm.Fields[0].Setting.Rule.Reason == first && w.Unapply.IsEnabled && !w.Run.IsEnabled,
            "A reason alone does not configure a column");
        editor.Methods.SelectedValue = Method.Blank;
        Click(editor.Commit);
        w.Fields.SelectedIndex = 1;
        editor.Methods.SelectedValue = Method.Keep;
        editor.Reason.Text = second;
        Click(editor.Commit);
        w.Fields.SelectedIndex = 2;
        editor.Methods.SelectedValue = Method.HmacSha256;
        editor.Reason.Text = "機密 " + editor.Secret.Text.ToLowerInvariant();
        Check(!editor.Commit.IsEnabled && editor.Error.Text.Contains("秘密鍵"), "Never store the current key as a reason");
        editor.Reason.Text = "自由記載欄は削除";
        editor.Methods.SelectedValue = Method.Blank;
        Click(editor.Commit);
        w.Fields.SelectedIndex = 0;
        w.Fields.SelectedItems.Add(w.Fields.Items[1]);
        Check(editor.MixedReasons.IsVisible && editor.Reason.Text == "", "Different reasons are explicit in multi-selection");
        editor.ApplySimple(Method.Blank);
        Check(vm.Fields[0].Setting.Rule.Reason == first && vm.Fields[1].Setting.Rule.Reason == second && vm.Ready,
            "Quick method-only edits preserve the individual reasons");
        w.Fields.SelectedIndex = 1;
        editor.ApplySimple(Method.Keep);
        w.Fields.SelectedIndex = 0;
        await render("reason-editor", w);
        Click(w.SaveNew);
        await render(null, w);
        Click(w.ReloadFile);
        await render(null, w);
        Check(vm.Active != null && editor.Reason.Text == first && vm.Fields[1].Setting.Rule.Reason == second,
            "Reloaded layout includes multiline reason");
        w.DictionaryTab.IsChecked = true;
        Click(w.DictionaryPanel.NewGroup);
        await render("reason-dictionary", w);
        var files = new GroupStore(folder);
        var group = files.Read(dialogs.Name);
        Check(group.Entries[0].Reason == first && group.Entries[1].Reason == second &&
            group.Entries[2].Reason == "自由記載欄は削除", "Dictionary stored the edited reasons");
        w.WorkTab.IsChecked = true;
        w.Fields.SelectAll();
        editor.Reason.Text = "共通の理由";
        Click(editor.Commit);
        Check(vm.Fields.All(f => f.Setting.Rule.Reason == "共通の理由") && vm.Kept == 1,
            "Editing only reasons across different methods preserves those methods");
        dialogs.Choice = new RuleChoice(0, true);
        Click(w.ApplyGroup);
        await render(null, w);
        Check(dialogs.Conflicts == 1 && vm.Fields.All(f => f.Setting.Rule.Reason == "共通の理由"),
            "Apply dictionary uses one batch choice for three reason conflicts");
        dialogs.Choice = new RuleChoice(1, true);
        Click(w.ApplyGroup);
        await render(null, w);
        Check(dialogs.Conflicts == 2 && editor.Reason.Text == first && vm.Fields[1].Setting.Rule.Reason == second,
            "All after restores each corresponding dictionary reason");
        w.Fields.SelectAll();
        Click(editor.EraseReason);
        Click(editor.Commit);
        Check(vm.Fields.All(f => f.Setting.Rule.Reason == null) && vm.Kept == 1, "Explicit reason-only clear");
        dialogs.Choice = new RuleChoice(0, true);
        Click(w.SaveGroup);
        await render(null, w);
        Check(dialogs.Conflicts == 3 && files.Read(group.Name).Entries.SequenceEqual(group.Entries),
            "All before in dictionary update leaves file unchanged");
        dialogs.Choice = new RuleChoice(1, true);
        Click(w.SaveGroup);
        await render(null, w);
        Check(dialogs.Conflicts == 4 && files.Read(group.Name).Entries.All(x => x.Reason == null),
            "All after in dictionary update clears all three reasons");
    }

    private static async Task VerifyConflictDialog(RenderView render)
    {
        var choices = new RuleOption[]
        {
            new("変更前　CSV 1 列目", new(Method.Keep, new(), "集計で必要なため保持")),
            new("変更後　辞書の設定", new(Method.Blank, new(), "外部検証では不要なため削除"))
        };
        var conflict = new GroupConflict("取引先", choices) { Total = 3 };
        static GroupReviewWindow Dialog(GroupConflict value) => new(value)
        {
            Left = -12000, Top = -12000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual
        };
        var preview = Dialog(conflict);
        preview.Show();
        await render("reason-conflict", preview);
        Check(preview.AllBefore.IsVisible && preview.AllAfter.IsEnabled && !preview.Accept.IsEnabled,
            "Batch buttons available without selecting a single row");
        preview.Width = preview.MinWidth;
        preview.Height = preview.MinHeight;
        await render("reason-conflict-small", preview);
        preview.Close();

        foreach (int index in new[] { 0, 1 })
        {
            var modal = Dialog(conflict);
            modal.Loaded += (_, _) => modal.Dispatcher.InvokeAsync(
                () => Click(index == 0 ? modal.AllBefore : modal.AllAfter), DispatcherPriority.ApplicationIdle);
            Check(modal.ShowDialog() == true && modal.Selection == new RuleChoice(index, true),
                "Actual modal batch button returns the expected choice");
        }
        var ambiguous = Dialog(conflict with { Options = [.. choices, new("変更後　CSV 2 列目", Rule.Unset)] });
        Check(ambiguous.AllBefore.IsEnabled && !ambiguous.AllAfter.IsEnabled, "Do not guess among competing replacements");
        ambiguous.Close();
        var fresh = Dialog(conflict with { HasPrevious = false });
        Check(!fresh.AllBefore.IsEnabled && !fresh.AllAfter.IsEnabled, "New duplicate headers require individual selection");
        fresh.Close();
    }
}
