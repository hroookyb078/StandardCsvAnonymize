using System.IO;
using System.Windows;
using StandardCsvAnonymize.App;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

internal static partial class Program
{
    private static async Task VerifyRecoveryAndReasons(string root, RenderView render)
    {
        var local = new SettingsProfile(Path.Combine(root, "profile"));
        string library = Path.Combine(root, "shared");
        string portable = Path.Combine(root, "portable-app");
        var portableProfile = new SettingsProfile(portable);
        portableProfile.Save(portableProfile.Defaults with { SampleSize = 31 });
        local.Save(local.Defaults with { SampleSize = 12, LayoutFolder = library });
        string settingsJson = File.ReadAllText(local.ConfigPath);
        string portableJson = File.ReadAllText(portableProfile.ConfigPath);
        var headers = new[] { "取引先", "区分", "備考" };
        var fallback = Mapping.Create("既定フォルダーの設定", headers,
            headers.Select(x => new Assignment(x, new(Method.Keep, new()), Origin.Manual)).ToArray());
        new LayoutStore(local.Defaults.LayoutFolder).Save(fallback);
        new GroupStore(local.Defaults.LayoutFolder).Save(MaskingGroup.Create("既定の辞書"));
        var source = Path.Combine(root, "取引.csv");
        File.WriteAllText(source, "取引先,区分,備考\nサンプル,一般,確認用\n予備,通常,検証用");
        string? offline = portable;
        var storage = new StorageAccess(path =>
            path.Equals(Volatile.Read(ref offline), StringComparison.OrdinalIgnoreCase) ? StorageState.Disconnected :
            path == library || path == portable ? StorageState.Remote : StorageState.Local);

        MainWindow Show(TestDialogs dialogs, string? exe = null)
        {
            var window = new MainWindow(local.Folder, dialogs, storage, exe)
            {
                ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -12000, Top = -12000, Width = 1210, Height = 820
            };
            dialogs.DisplayedHeaders = () => window.Fields.Items.Cast<FieldView>().Select(f => f.Setting.Header).ToArray();
            window.Show();
            return window;
        }

        var first = new TestDialogs();
        var w = Show(first, portable);
        await render(null, w);
        Check(first.LastNotification.Contains("接続") && !first.LastNotification.Contains(portable) &&
            w.OptionsPanel.SampleNote.Text.Contains(" 50 ") && w.OptionsPanel.Folder.Text == local.Defaults.LayoutFolder &&
            w.OptionsPanel.AutoApply.IsChecked == false && w.OptionsPanel.Mode.Text.Contains("一時切替"),
            "Offline portable settings use temporary defaults without leaking the original location");
        w.Close();
        Check(File.ReadAllText(portableProfile.ConfigPath) == portableJson, "Failed portable read must not write");

        offline = library;
        var second = new TestDialogs { Path = source };
        w = Show(second);
        await render(null, w);
        Check(second.LastNotification.Contains("既定フォルダー") && w.OptionsPanel.SampleNote.Text.Contains(" 12 ") &&
            w.OptionsPanel.Folder.Text == local.Defaults.LayoutFolder && w.Layouts.Items.Count == 1 &&
            w.OptionsPanel.AutoApply.IsChecked == false && w.Groups.Items.Count == 2,
            "Offline library retains user settings but switches both lists and disables auto-apply");
        Click(w.OpenFirst);
        await render(null, w);
        Check(w.DataContext is Workspace { Active: null, Pending: 3 } && w.CurrentGroup == null,
            "A same-header layout from the fallback location must not activate automatically");
        w.Close();
        Check(File.ReadAllText(local.ConfigPath) == settingsJson, "Temporary defaults never replace user settings");

        offline = null;
        var d = new TestDialogs { Path = source, Name = "理由の確認" };
        w = Show(d);
        var vm = (Workspace)w.DataContext;
        await render(null, w);
        Check(w.OptionsPanel.Folder.Text == library && w.OptionsPanel.AutoApply.IsChecked == true,
            "A new launch retries the configured folder");
        Click(w.OpenFirst);
        await render(null, w);
        await VerifyReasonEditor(w, vm, d, library, render);

        string groupJson = File.ReadAllText(Path.Combine(library, d.Name + GroupStore.Extension));
        var previous = vm.Data;
        w.Editor.Reason.Text = "編集中の理由";
        offline = d.Path = Path.Combine(root, "unavailable.csv");
        OpenFromMenu(w);
        await render(null, w);
        Check(d.LastNotification.Contains("接続") && !d.LastNotification.Contains(offline) &&
            vm.Data == previous && w.Editor.Reason.Text == "編集中の理由" && w.Editor.HasDraft,
            "A failed CSV open preserves the working file and pending edits");
        offline = d.Path = Path.Combine(root, "unavailable-folder");
        OpenFromMenu(w, true);
        await render(null, w);
        Check(!w.Folders.IsVisible && vm.Data == previous && w.Editor.HasDraft, "Failed folder open returns to previous workspace");
        d.Path = Path.GetDirectoryName(source)!;
        OpenFromMenu(w, true);
        await render(null, w);
        Check(w.Folders.Root != null && w.Folders.IsVisible, "Open a reachable folder");
        offline = d.Path;
        Click(w.Folders.Refresh);
        await render(null, w);
        Check(w.Folders.Root == null && !w.Folders.IsVisible && vm.Data == previous && w.Editor.HasDraft,
            "Clear a disconnected tree on refresh without discarding the document");
        w.OptionsPanel.Ending.SelectedValue = LineEnding.Lf;
        offline = library;
        Click(w.ReloadGroups);
        await render(null, w);
        Check(vm.Loaded && vm.Active == null && vm.Dirty && w.CurrentGroup == null && !w.SaveGroup.IsEnabled &&
            !w.Update.IsEnabled && w.Editor.HasDraft && w.Editor.Reason.Text == "編集中の理由" &&
            w.OptionsPanel.Ending.SelectedValue is LineEnding.Lf && w.OptionsPanel.Folder.Text == local.Defaults.LayoutFolder &&
            w.OptionsPanel.AutoApply.IsChecked == false && w.Groups.Items.Count == 2 && w.Layouts.Items.Count == 1 &&
            d.LastNotification.Contains("自動適用を停止"), "Mid-session failure detaches stale library but preserves drafts");
        Check(groupJson == File.ReadAllText(Path.Combine(library, d.Name + GroupStore.Extension)) &&
            settingsJson == File.ReadAllText(local.ConfigPath), "An offline refresh changes no files");
        w.SettingsTab.IsChecked = true;
        w.OptionsPanel.Folder.Text = library;
        offline = null;
        Click(w.OptionsPanel.SaveOptions);
        await render(null, w);
        Check(w.OptionsPanel.Folder.Text == library && local.Read() is { SampleSize: 12, OutputEnding: LineEnding.Lf } &&
            !w.OptionsPanel.Mode.Text.Contains("一時切替") && w.CurrentGroup == null, "Explicit reconnection via settings");
        w.WorkTab.IsChecked = true;
        Click(w.Editor.Commit);
        offline = d.Path = Path.Combine(root, "must-not-write.csv");
        Click(w.Run);
        await render(null, w);
        Check(!File.Exists(offline) && d.LastNotification.Contains("接続") && vm.Data == previous,
            "Offline output never writes or silently redirects");
        offline = library;
        w.Layouts.SelectedIndex = 0;
        var plan = vm.Plan();
        Click(w.ApplyLayout);
        await render(null, w);
        Check(vm.Active == null && vm.Plan().SequenceEqual(plan) && d.LastNotification.Contains("既定フォルダー"),
            "A previously visible layout must be checked before manual application");
        w.Close();

        offline = local.Folder;
        var last = new TestDialogs();
        w = Show(last);
        await render(null, w);
        Check(last.LastNotification.Contains("接続") && w.OptionsPanel.SampleNote.Text.Contains(" 50 ") &&
            w.OptionsPanel.AutoApply.IsChecked == false, "Unavailable user profile also uses defaults");
        w.Close();

        await VerifyUnresponsiveStorage(local, portable, render);
        await VerifyConflictDialog(render);
    }

    private static async Task VerifyUnresponsiveStorage(SettingsProfile local, string exe, RenderView render)
    {
        var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var storage = new StorageAccess(path =>
        {
            if (path == local.Defaults.LayoutFolder) return StorageState.Disconnected;
            if (path != exe) return StorageState.Local;
            began.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            ended.TrySetResult();
            return StorageState.Remote;
        }, TimeSpan.FromMilliseconds(800));
        var dialogs = new TestDialogs();
        var window = new MainWindow(local.Folder, dialogs, storage, exe)
        {
            ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -12000, Top = -12000
        };
        try
        {
            window.Show();
            await began.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await window.Dispatcher.InvokeAsync(() => { });
            Check(window.Busy.IsVisible && !ended.Task.IsCompleted, "UI still dispatches while Windows is not responding");
            await render(null, window);
            Check(dialogs.Notifications.Count == 2 && dialogs.Notifications[0].Contains("接続状態を確認できません") &&
                dialogs.Notifications[1].Contains("一覧を空") && window.Layouts.Items.Count == 0 &&
                window.CurrentGroup == null && window.Shell.IsEnabled && window.OptionsPanel.SampleNote.Text.Contains(" 50 "),
                "Unavailable local fallback has no recursive retry and leaves a usable application");
        }
        finally
        {
            release.Set();
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await render(null, window);
            window.Close();
        }
        Check(dialogs.Notifications.Count == 2 && window.OptionsPanel.SampleNote.Text.Contains(" 50 "),
            "Late native status cannot overwrite fallback settings");
    }
}
