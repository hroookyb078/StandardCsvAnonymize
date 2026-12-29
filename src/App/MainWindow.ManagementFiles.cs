using System.ComponentModel;
using System.IO;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.App;

public partial class MainWindow
{
    private Dictionary<string, GroupFile> _groupFiles = new(StringComparer.Ordinal);

    private async void FileCommand(object row, ManagedFileAction action)
    {
        var folder = _settings.LayoutFolder;
        Func<string> resolve;
        if (row is LayoutView view && _library.Layouts.Contains(view.Layout))
        {
            var store = Store;
            resolve = () => store.ManagedPath(view.Layout.Id);
        }
        else if (row is string name && _groupFiles.ContainsKey(name))
        {
            var store = GroupFiles;
            resolve = () => store.ManagedPath(name);
        }
        else return;

        await Execute("保存ファイルを確認中", async (_, _) =>
        {
            string path = await _storage.ReadAsync(folder, resolve);
            if (action == ManagedFileAction.CopyPath)
            {
                try { _dialogs.CopyPath(path); }
                catch (Exception) { throw new UserError("パスをコピーできません。もう一度お試しください。"); }
                Status.Text = "ファイルのパスをコピーしました。共有前に内容を確認してください。";
                return;
            }
            try
            {
                // The shell may block on a remote folder. Do not replay an action after a timeout.
                await Task.Run(() =>
                {
                    if (action == ManagedFileAction.Explorer)
                        _dialogs.ShowInExplorer(new FolderEntry(Path.GetFileName(path), path, false));
                    else _dialogs.OpenEditor(path);
                });
                Status.Text = action == ManagedFileAction.Explorer ? "保存ファイルをエクスプローラーで表示しました。" :
                    "既定のエディタで開きました。外部で変更した場合は「再読み込み」で確認してください。";
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                throw new UserError(action == ManagedFileAction.Explorer ? "エクスプローラーで表示できませんでした。" :
                    "ファイルを開けません。Windows の .json の既定のアプリとアクセス権を確認してください。");
            }
        }, loading: true);
    }

    private static string DeletionSummary(string[] names)
    {
        const int limit = 6;
        static string Short(string name) => name.Length <= 64 ? name :
            name[..(char.IsHighSurrogate(name[63]) ? 63 : 64)] + "…";
        return string.Join("\n", names.Take(limit).Select(name => "・" + Short(name))) +
            (names.Length > limit ? $"\nほか {names.Length - limit:N0} 件" : "");
    }

    private void DeleteLayout(Layout[] layouts)
    {
        if (layouts.Length == 0 || LibraryPanel.HasDraft || !_library.Layouts.ToHashSet().IsSupersetOf(layouts)) return;
        var store = Store;
        DeleteFiles<Layout>("レイアウト", layouts.Select(l => l.Name).ToArray(),
            removed => store.DeleteMany(layouts, removed),
            l => { if (_work.Active?.Id == l.Id) _work.Attach(null); },
            () => LoadLibrary());
    }

    private void DeleteGroup(string[] names)
    {
        if (names.Length == 0 || DictionaryPanel.HasDraft || !names.All(_groupFiles.ContainsKey)) return;
        var store = GroupFiles;
        var selected = CurrentGroup;
        var files = names.Select(n => _groupFiles[n]).ToArray();
        DeleteFiles<GroupFile>("辞書", names, removed => store.DeleteMany(files, selected, removed),
            file => _work.DictionaryRemoved(file.Name),
            () => PopulateGroups(selected?.Name));
    }

    private async void DeleteFiles<T>(string kind, string[] names, Action<Action<T>> delete,
        Action<T> detach, Func<Task> reload)
    {
        if (!Confirm($"選択した{kind} {names.Length:N0} 件のファイルを削除しますか？\n{DeletionSummary(names)}\n\n" +
            "この操作は取り消せません。開いている CSV の列設定は変更しません。", kind + "の削除")) return;
        await Execute(kind + "を削除中", async (_, _) =>
        {
            var removed = new List<T>();
            Exception? failure = null;
            try { await _storage.WriteAsync(_settings.LayoutFolder, () => delete(removed.Add)); }
            catch (Exception ex) when (removed.Count != 0) { failure = ex; }
            foreach (var item in removed) detach(item);
            string status = $"{kind}を {removed.Count:N0} 件削除しました。";
            if (failure is StorageException disconnected)
            {
                Warn(status + "\n残りのファイルを確認してください。\n" + await StorageWarning(disconnected));
                return;
            }
            await reload();
            if (failure != null) Warn(status + "\n残りのファイルを確認してください。\n" + Explain(failure));
            else Status.Text = status + "現在の列設定は変更していません。";
        }, loading: true);
    }
}
