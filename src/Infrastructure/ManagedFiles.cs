using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.Infrastructure;

// Only paths computed from the store's ID or validated dictionary name may reach the shell.
internal static class ManagedFiles
{
    internal static string ExistingJson(string folder, string path)
    {
        string file = Path.GetFullPath(path);
        if (!string.Equals(Path.GetDirectoryName(file), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)),
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetExtension(file), ".json", StringComparison.OrdinalIgnoreCase) ||
            file.AsSpan(Path.GetPathRoot(file)!.Length).Contains(':'))
            throw new UserError("保存先の JSON ファイルを選び直してください。");
        FolderCatalog.CheckEntry(folder, file);
        if ((File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.System)) != 0)
            throw new UserError("リンクやシステムファイルは操作できません。");
        return file;
    }

    // The caller holds the store's writer lock. Preflight the entire selection before
    // deleting any file. Report commits individually in case a share drops mid-write.
    internal static void Delete<T>(IReadOnlyList<T> selection, Func<T, Destination> prepare, Action<T> removed)
    {
        if (selection.Count == 0) throw new UserError("削除するファイルを選択してください。");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new Destination[selection.Count];
        for (int i = 0; i < selection.Count; i++)
        {
            var target = targets[i] = prepare(selection[i]);
            if (!target.Exists || !seen.Add(target.Path))
                throw new UserError("削除対象を確認できません。一覧を再読み込みしてください。");
            if ((File.GetAttributes(target.Path) & FileAttributes.ReadOnly) != 0)
                throw new UserError("読み取り専用のファイルがあります。削除する対象を確認してください。");
        }
        for (int i = 0; i < targets.Length; i++)
        {
            targets[i].Check(true);
            File.Delete(targets[i].Path);
            removed(selection[i]);
        }
    }
}
