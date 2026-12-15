using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.Infrastructure;

public sealed class GroupStore(string folder)
{
    public const string Extension = ".group.json";

    public static void ValidateName(string name)
    {
        Layout.ValidateName(name, "グループ");
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') ||
            stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && stem[..3] is "COM" or "LPT" && "0123456789¹²³".Contains(stem[3])))
            throw new UserError("グループ名には Windows のファイル名として有効な名前を指定してください。");
    }

    private string FileName(string name)
    {
        ValidateName(name);
        return Path.Combine(folder, name + Extension);
    }

    public string[] Names()
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*" + Extension, new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
                IgnoreInaccessible = false,
                MatchCasing = MatchCasing.CaseInsensitive
            }).Select(path => Path.GetFileName(path)[..^Extension.Length])
              .Where(n => n.Length is > 0 and <= 80).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        catch (DirectoryNotFoundException) { return []; }
    }

    public MaskingGroup Read(string name)
    {
        string file = FileName(name);
        if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
            throw new UserError("グループにはリンク先でなく通常のファイルを選択してください。");
        var data = JsonFiles.Read<MaskingGroup>(file);
        data.Validate();
        if (data.Name != name) throw new UserError("グループ名とファイル名が一致しません。");
        return data;
    }

    public void CheckCurrent(MaskingGroup expected)
    {
        var current = Read(expected.Name);
        if (current.SavedAt != expected.SavedAt || !current.Entries.SequenceEqual(expected.Entries))
            throw new UserError("グループが別の操作で変更されました。グループを選び直してから再試行してください。");
    }

    public void Save(MaskingGroup group, MaskingGroup? previous = null)
    {
        group.Validate();
        string path = FileName(group.Name);
        if (previous != null && previous.Name != group.Name)
            throw new UserError("グループを別の名前で更新できません。");
        using var guard = WriteGuard.Acquire(folder, ".standardcsv-group.lock", "グループ");
        var target = new Destination(path);
        if (previous != null) CheckCurrent(previous);
        else if (target.Exists) throw new UserError("同名のグループがあります。別の名前を入力してください。");
        JsonFiles.Write(target, group, previous != null);
    }
}
