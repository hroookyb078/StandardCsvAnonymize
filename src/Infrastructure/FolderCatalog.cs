namespace StandardCsvAnonymize.Infrastructure;

public sealed record FolderEntry(string Name, string FullPath, bool IsFolder)
{
    public bool CanOpen => IsFolder || Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
}

public static class FolderCatalog
{
    // An expanded item may have been replaced since the tree was displayed.
    public static void CheckEntry(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException();
        if (new DirectoryInfo(root).LinkTarget != null) throw new IOException();
        if (relative == ".") return;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar))
        {
            root = Path.Combine(root, part);
            var attributes = File.GetAttributes(root);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                FileSystemInfo info = attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(root) : new FileInfo(root);
                if (info.LinkTarget != null) throw new IOException();
            }
        }
    }

    // Enumerate one level only. Never follow child links out of the selected tree
    // or load file contents simply because a directory was expanded.
    public static FolderEntry[] List(string path, CancellationToken token = default)
    {
        var directory = new DirectoryInfo(path);
        token.ThrowIfCancellationRequested();
        if (directory.LinkTarget != null) throw new IOException();
        var entries = new List<FolderEntry>();
        foreach (var item in directory.EnumerateFileSystemInfos("*", new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            IgnoreInaccessible = false
        }))
        {
            token.ThrowIfCancellationRequested();
            if (item.Attributes.HasFlag(FileAttributes.ReparsePoint) && item.LinkTarget != null) continue;
            entries.Add(new(item.Name, item.FullName, item is DirectoryInfo));
        }
        return entries.OrderByDescending(x => x.IsFolder)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}
