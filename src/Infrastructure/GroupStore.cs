using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.Infrastructure;

public sealed record GroupFile(string Name, long Size, DateTime ModifiedUtc);

public sealed class GroupStore(string folder)
{
    // Keep the original file format and writer lock for compatibility with v0.4.
    public const string Extension = ".group.json";
    private FileStream Acquire() => WriteGuard.Acquire(folder, ".standardcsv-group.lock", "辞書");

    public static void ValidateName(string name)
    {
        Layout.ValidateName(name, "辞書");
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') ||
            stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && stem[..3] is "COM" or "LPT" && "0123456789¹²³".Contains(stem[3])))
            throw new UserError("辞書名には Windows のファイル名として有効な名前を指定してください。");
    }

    private string FileName(string name)
    {
        ValidateName(name);
        return Path.Combine(folder, name + Extension);
    }

    public string ManagedPath(string name) => ManagedFiles.ExistingJson(folder, FileName(name));

    private static GroupFile Snapshot(FileInfo file) =>
        new(file.Name[..^Extension.Length], file.Length, file.LastWriteTimeUtc);

    public GroupFile Snapshot(string name) => Snapshot(new FileInfo(FileName(name)));

    public string[] Names() => Catalog().Select(f => f.Name).ToArray();

    // Keep the list lightweight. Read and validate full dictionaries only on demand.
    public GroupFile[] Catalog()
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*" + Extension, new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
                IgnoreInaccessible = false,
                MatchCasing = MatchCasing.CaseInsensitive
            }).Select(Snapshot).Where(f => f.Name.Length is > 0 and <= 80)
              .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        catch (DirectoryNotFoundException) { return []; }
    }

    public static MaskingGroup Import(string file)
    {
        if (!file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
            (File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new UserError("辞書には通常の JSON ファイルを選択してください。");
        var data = JsonFiles.Read<MaskingGroup>(file);
        data.Validate();
        ValidateName(data.Name);
        return data;
    }

    public MaskingGroup Read(string name)
    {
        var data = Import(FileName(name));
        if (data.Name != name) throw new UserError("辞書名とファイル名が一致しません。");
        return data;
    }

    public void Export(MaskingGroup group, Destination target, bool overwrite)
    {
        group.Validate();
        SettingsProfile.ValidateExport(target);
        CheckCurrent(group);
        JsonFiles.Write(target, group, overwrite);
    }

    public void CheckCurrent(MaskingGroup expected)
    {
        var current = Read(expected.Name);
        if (current.SavedAt != expected.SavedAt || !current.Entries.SequenceEqual(expected.Entries))
            throw new UserError("辞書が別の操作で変更されました。辞書を選び直してから再試行してください。");
    }

    public void Save(MaskingGroup group, MaskingGroup? previous = null)
    {
        group.Validate();
        string path = FileName(group.Name);
        if (previous != null && previous.Name != group.Name)
            throw new UserError("辞書を別の名前で更新できません。");
        using var guard = Acquire();
        Write(group, path, previous);
    }

    private void Write(MaskingGroup group, string path, MaskingGroup? previous)
    {
        var target = new Destination(path);
        if (previous != null) CheckCurrent(previous);
        else if (target.Exists) throw new UserError("同名の辞書があります。別の名前を入力してください。");
        JsonFiles.Write(target, group, previous != null);
    }

    public MaskingGroup Copy(MaskingGroup original, string name, bool rename)
    {
        var copy = original with { Name = name, SavedAt = DateTimeOffset.UtcNow };
        copy.Validate();
        string path = FileName(name);
        using var guard = Acquire();
        var source = new Destination(FileName(original.Name));
        CheckCurrent(original);
        // The name is embedded in the JSON. Publish the new file before removing the old one.
        Write(copy, path, null);
        if (!rename) return copy;
        try
        {
            source.Check(true);
            File.Delete(source.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UserError)
        {
            throw new UserError("新しい辞書は保存しましたが、元の辞書を削除できませんでした。辞書一覧を再読み込みして確認してください。");
        }
        return copy;
    }

    public void Delete(MaskingGroup group) => DeleteMany([Snapshot(group.Name)], group, _ => { });

    public void DeleteMany(IReadOnlyList<GroupFile> files, MaskingGroup? current, Action<GroupFile> removed)
    {
        using var guard = Acquire();
        ManagedFiles.Delete(files, file =>
        {
            var target = new Destination(ManagedPath(file.Name));
            if (current?.Name == file.Name) CheckCurrent(current);
            else
            {
                if (Snapshot(file.Name) != file)
                    throw new UserError("辞書が変更されました。一覧を再読み込みしてください。");
                Read(file.Name);
            }
            return target;
        }, removed);
    }
}
