using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.Infrastructure;

public sealed record Library(Layout[] Layouts, int Unreadable);

public sealed class LayoutStore(string folder)
{
    private string FileName(Guid id) => Path.Combine(folder, $"{id:N}.layout.json");

    public static Layout Import(string path)
    {
        var layout = JsonFiles.Read<Layout>(path);
        layout.Validate();
        return layout;
    }

    public void Export(Layout layout, Destination target, bool overwrite)
    {
        layout.Validate();
        SettingsProfile.ValidateExport(target);
        JsonFiles.Write(target, layout, overwrite);
    }

    public Library Read(CancellationToken token = default)
    {
        var valid = new List<Layout>();
        int unreadable = 0;
        IEnumerable<string> paths;
        try { paths = Directory.EnumerateFiles(folder, "*.layout.json"); }
        catch (DirectoryNotFoundException) { return new([], 0); }
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var layout = Import(path);
                if (!string.Equals(Path.GetFileName(path), Path.GetFileName(FileName(layout.Id)),
                    StringComparison.OrdinalIgnoreCase)) unreadable++;
                else valid.Add(layout);
            }
            catch (Exception ex) when (ex is UserError or IOException or UnauthorizedAccessException)
            {
                unreadable++;
            }
        }
        return new(valid.OrderByDescending(l => l.SavedAt).ToArray(), unreadable);
    }

    // Serialize writers across instances. Compare the version the user actually reviewed.
    private FileStream Acquire()
    {
        Directory.CreateDirectory(folder);
        try
        {
            return new FileStream(Path.Combine(folder, ".standardcsv.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException) { throw new UserError("レイアウトをロックできません。少し待ってから再試行してください。"); }
    }

    private Destination GetCurrent(Layout expected)
    {
        var target = new Destination(FileName(expected.Id));
        if (target.Exists)
        {
            var current = Import(target.Path);
            if (current.Name == expected.Name && current.SavedAt == expected.SavedAt &&
                current.Columns.SequenceEqual(expected.Columns)) return target;
        }
        throw new UserError("保存済み設定が変更されました。一覧を再読み込みしてください。");
    }

    public void Save(Layout layout, Layout? previous = null)
    {
        layout.Validate();
        using var handle = Acquire();
        if (previous != null && (previous.Id != layout.Id ||
            !previous.Matches(layout.Columns.Select(c => c.Header))))
            throw new UserError("異なるレイアウトは新規保存してください。");
        var target = previous == null ? new Destination(FileName(layout.Id)) : GetCurrent(previous);
        if (Read().Layouts.Any(l => l.Id != layout.Id &&
            string.Equals(l.Name, layout.Name, StringComparison.OrdinalIgnoreCase)))
            throw new UserError("同じ名前が使用されています。別のレイアウト名を入力してください。");
        JsonFiles.Write(target, layout, previous != null);
    }

    public void Delete(Layout layout)
    {
        using var handle = Acquire();
        var target = GetCurrent(layout);
        target.Check(true);
        File.Delete(target.Path);
    }
}
