using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.Infrastructure;

public sealed record Preferences(int SchemaVersion, int SampleSize, CsvEncoding InputEncoding,
    CsvEncoding OutputEncoding, LineEnding OutputEnding, string LayoutFolder,
    bool AutoApply = true, PersonalTerm[]? PersonalItems = null)
{
    public static string Root => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "StandardCsvAnonymize");

    public static Preferences Default => new(1, 50, CsvEncoding.Auto, CsvEncoding.Auto, LineEnding.Auto,
        Path.Combine(Root, "Layouts"));

    public void Validate()
    {
        if (PersonalItems != null) _ = new PersonalNames(PersonalItems);
        if (SchemaVersion != 1 || SampleSize is < 1 or > 500 || InputEncoding == CsvEncoding.Utf8Bom ||
            !Enum.IsDefined(InputEncoding) || !Enum.IsDefined(OutputEncoding) || !Enum.IsDefined(OutputEnding) ||
            string.IsNullOrWhiteSpace(LayoutFolder) || !Path.IsPathFullyQualified(LayoutFolder) ||
            LayoutFolder.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            throw new UserError("アプリ設定が不正です。保存先、サンプル件数、文字コードを確認してください。");
    }
}

public sealed record PersonalDictionary(int SchemaVersion, PersonalTerm[] Items)
{
    public static PersonalTerm[] Import(string path)
    {
        var data = JsonFiles.Read<PersonalDictionary>(path);
        if (data.SchemaVersion != 1) throw new UserError("未対応の個人情報項目ファイルです。");
        _ = new PersonalNames(data.Items);
        return data.Items;
    }

    public static void Export(PersonalTerm[] items, Destination destination, bool overwrite)
    {
        _ = new PersonalNames(items);
        SettingsProfile.ValidateExport(destination, personalItems: true);
        JsonFiles.Write(destination, new PersonalDictionary(1, items), overwrite);
    }
}

public sealed class SettingsProfile
{
    private sealed record SettingsFile(int SchemaVersion, int SampleSize = 50,
        CsvEncoding InputEncoding = CsvEncoding.Auto, CsvEncoding OutputEncoding = CsvEncoding.Auto,
        LineEnding OutputEnding = LineEnding.Auto, string LayoutFolder = "Layouts", bool AutoApply = true,
        string[]? PersonalHeaders = null);

    private const string Config = "setting.json";
    private const string Legacy = "settings.json";
    private const string Terms = "personal-items.json";
    public string Folder { get; }
    public bool Portable { get; }
    public string ConfigPath => Path.Combine(Folder, Config);
    public string TermsPath => Path.Combine(Folder, Terms);
    public Preferences Defaults => Preferences.Default with { LayoutFolder = Path.Combine(Folder, "Layouts") };

    // File.Exists hides disconnected drives and permission errors as "missing".
    private static bool Exists(string path)
    {
        try { return !File.GetAttributes(path).HasFlag(FileAttributes.Directory); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    public bool HasFiles() => Exists(ConfigPath) || Exists(TermsPath);

    public SettingsProfile(string userFolder, string? executableFolder = null)
    {
        Portable = executableFolder != null && Exists(Path.Combine(executableFolder, Config));
        Folder = Path.GetFullPath(Portable ? executableFolder! : userFolder);
    }

    private (Preferences Preferences, string[]? LegacyTerms) ReadConfig()
    {
        string path = !Portable && !Exists(ConfigPath) ? Path.Combine(Folder, Legacy) : ConfigPath;
        SettingsFile file;
        try { file = JsonFiles.Read<SettingsFile>(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { file = new(1); }
        if (string.IsNullOrWhiteSpace(file.LayoutFolder)) throw new UserError("レイアウト保存先を確認してください。");
        var prefs = new Preferences(file.SchemaVersion, file.SampleSize, file.InputEncoding,
            file.OutputEncoding, file.OutputEnding, Path.GetFullPath(file.LayoutFolder, Folder), file.AutoApply);
        prefs.Validate();
        return (prefs, file.PersonalHeaders);
    }

    public Preferences Read() => Read(null);

    public Preferences Read(Action<string>? warn)
    {
        Preferences prefs;
        string[]? inline;
        try { (prefs, inline) = ReadConfig(); }
        catch (Exception e) when (warn != null && !StorageAccess.IsNetworkError(e) &&
            e is UserError or IOException or UnauthorizedAccessException or ArgumentException)
        {
            warn("一般設定を読み込めません。既定値を使用し、自動適用を停止しました。設定を保存する前にファイルと保存先を確認してください。");
            prefs = Defaults with { AutoApply = false };
            inline = null;
        }
        try
        {
            return prefs with { PersonalItems = PersonalDictionary.Import(TermsPath) };
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // First launch or migration from a version with inline header names.
        }
        catch (Exception e) when (warn != null && !StorageAccess.IsNetworkError(e) &&
            e is UserError or IOException or UnauthorizedAccessException)
        {
            warn("personal-items.json を読み込めません。個人情報の項目名称は基本セットを使用し、自動適用を停止しました。保存前に元のファイルを確認してください。");
            return prefs with { AutoApply = false };
        }
        if (inline is not { } old) return prefs;
        if (old.Length > 500 || old.Any(string.IsNullOrWhiteSpace))
            throw new UserError("旧版の個人情報項目を確認してください。");
        // v0.2 saved the full preset even when only the CSV preferences had been changed.
        if (old.SequenceEqual(new[] { "氏名", "名前", "姓", "生年月日", "誕生日", "フリガナ", "ふりがな", "カナ氏名",
            "住所", "所在地", "郵便番号", "電話", "携帯", "FAX", "メール", "マイナンバー", "個人番号", "口座番号",
            "カード番号", "会員番号", "顧客番号", "社員番号", "name", "address", "email", "phone", "tel",
            "birthday", "date of birth", "postcode" })) return prefs;
        var defaults = PersonalNames.Defaults;
        var migrated = old.Select(name => new PersonalTerm(name,
            defaults.FirstOrDefault(t => t.Name == name)?.Category ?? PersonalCategory.Direct, MatchMode.Partial)).ToArray();
        _ = new PersonalNames(migrated);
        return prefs with { PersonalItems = migrated };
    }

    public void Save(Preferences value, bool createLayoutFolder = true)
    {
        value.Validate();
        if (createLayoutFolder) Directory.CreateDirectory(value.LayoutFolder);
        using var guard = WriteGuard.Acquire(Folder, ".standardcsv-settings.lock", "アプリ設定");
        var config = new Destination(ConfigPath);
        var terms = new Destination(TermsPath);
        if ((config.Exists && File.GetAttributes(ConfigPath).HasFlag(FileAttributes.ReadOnly)) ||
            (terms.Exists && File.GetAttributes(TermsPath).HasFlag(FileAttributes.ReadOnly)))
            throw new UserError("設定ファイルが読み取り専用です。書き込み可能な場所で保存してください。");

        string relative = Path.GetRelativePath(Folder, value.LayoutFolder);
        string layouts = !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && relative != ".."
            ? relative : value.LayoutFolder;
        var file = new SettingsFile(1, value.SampleSize, value.InputEncoding, value.OutputEncoding,
            value.OutputEnding, layouts, value.AutoApply);
        // Keep the old general settings if updating the second document fails.
        if (config.Exists && new FileInfo(ConfigPath).Length > JsonFiles.MaxSize)
            throw new UserError("既存の設定が大きすぎます。設定ファイルを確認してください。");
        var previous = config.Exists ? File.ReadAllBytes(ConfigPath) : null;
        JsonFiles.Write(config, file, true);
        var written = new Destination(ConfigPath);
        try { PersonalDictionary.Export(value.PersonalItems ?? PersonalNames.Defaults, terms, true); }
        catch
        {
            if (previous == null) { written.Check(true); File.Delete(ConfigPath); }
            else written.Write(stream => stream.Write(previous), true);
            throw;
        }
    }

    public static void ValidateExport(Destination target, bool personalItems = false)
    {
        string name = Path.GetFileName(target.Path);
        if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".layout.json", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(GroupStore.Extension, StringComparison.OrdinalIgnoreCase) ||
            new[] { Config, Legacy }.Contains(name, StringComparer.OrdinalIgnoreCase) ||
            (!personalItems && name.Equals(Terms, StringComparison.OrdinalIgnoreCase)))
            throw new UserError("共有用に別の JSON ファイル名を指定してください。設定ファイルの名前は使用できません。");
    }
}

internal static class JsonFiles
{
    internal const int MaxSize = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        MaxDepth = 12,
        Converters = { new StrictEnum<Method>(), new StrictEnum<CsvEncoding>(), new StrictEnum<LineEnding>(),
            new StrictEnum<DateUnit>(), new StrictEnum<AddressLevel>(), new StrictEnum<Rounding>(), new StrictEnum<HmacFormat>(),
            new StrictEnum<PersonalCategory>(), new StrictEnum<MatchMode>(), new StrictEnum<HeaderMatch>() }
    };

    private sealed class StrictEnum<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && reader.GetString() is { } name &&
                Enum.TryParse<T>(name, out var value) && Enum.GetName(value) == name) return value;
            throw new JsonException();
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(Enum.GetName(value) ?? throw new JsonException());
    }

    public static T Read<T>(string path) where T : class
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxSize) throw new UserError("設定ファイルが 16 MB を超えています。");
        try { return JsonSerializer.Deserialize<T>(stream, Options) ?? throw new JsonException(); }
        catch (JsonException) { throw new UserError("設定の形式・必須項目・処理方法を確認してください。"); }
    }

    public static void Write<T>(Destination destination, T value, bool overwrite)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Options);
        if (bytes.Length > MaxSize) throw new UserError("設定ファイルが 16 MB を超えています。");
        destination.Write(s => s.Write(bytes), overwrite);
    }
}
