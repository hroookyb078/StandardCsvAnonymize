using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.Tests;

public class SettingsTests : FileTests
{
    private static Layout Example => Mapping.Create("共有", ["氏名", "分類"],
        [new("氏名", new(Method.FixedValue, new(Value: "テスト")), Origin.Manual),
         new("分類", new(Method.Keep, new()), Origin.Manual)]);

    [Fact]
    public void SaveReloadUpdateConflictDuplicateDelete()
    {
        var store = new LayoutStore(Folder);
        var initial = Example;
        store.Save(initial);
        var actual = Assert.Single(store.Read().Layouts);
        Assert.Equal(initial.Columns, actual.Columns);
        var updated = initial with { Name = "改名", SavedAt = initial.SavedAt.AddMinutes(1) };
        store.Save(updated, actual);
        Assert.Throws<UserError>(() => store.Save(initial, actual));
        Assert.Throws<UserError>(() => store.Delete(actual));
        Assert.Throws<UserError>(() => store.Save(updated with { Id = Guid.NewGuid() }));
        store.Save(Example);
        Assert.Equal(2, store.Read().Layouts.Length);
        store.Delete(updated);
        Assert.Equal("共有", Assert.Single(store.Read().Layouts).Name);
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp"));
    }

    [Theory]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 2")]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 1,\"schemaVersion\": 1")]
    [InlineData("\"FixedValue\"", "\"Abc\"")]
    [InlineData("\"FixedValue\"", "\"Keep\"")]
    [InlineData("\"Keep\"", "1")]
    [InlineData("\"Keep\"", "\"Unset, Keep\"")]
    [InlineData("\"index\": 0", "\"index\": 4")]
    [InlineData("\"index\": 0,", "")]
    [InlineData("\"parameters\": {}", "\"parameters\": null")]
    [InlineData("\"value\"", "\"unknown\"")]
    public void StrictSchemaAndIsolation(string from, string to)
    {
        var store = new LayoutStore(Folder);
        store.Save(Example);
        var text = File.ReadAllText(Directory.GetFiles(Folder, "*.json").Single());
        Assert.Contains(from, text);
        var path = FileAt("bad.layout.json");
        File.WriteAllText(path, text.Replace(from, to));
        Assert.Throws<UserError>(() => LayoutStore.Import(path));
        var library = store.Read();
        Assert.Equal(1, library.Unreadable);
        Assert.Single(library.Layouts);
    }

    [Fact]
    public void NoSamplesOrSourcePathsPersisted()
    {
        var path = FileAt("sensitive.csv");
        File.WriteAllText(path, "氏名,分類\nSECRET_INPUT,SECRET_KEEP");
        var preview = CsvService.Inspect(path);
        var layout = Mapping.Create("for test", preview.Headers, Mapping.Apply(Example, preview.Headers));
        var store = new LayoutStore(Folder);
        store.Export(layout, new(FileAt("share.json")), false);
        var json = File.ReadAllText(FileAt("share.json"));
        Assert.DoesNotContain("SECRET", json);
        Assert.DoesNotContain("sensitive", json);
        Assert.Contains("テスト", json);
        Assert.Equal(layout.Columns, LayoutStore.Import(FileAt("share.json")).Columns);
    }

    [Fact]
    public void OlderSettingsLoadWithSafeDefaultsAndNewSettingsRoundTrip()
    {
        File.WriteAllText(FileAt("settings.json"), """
            {"schemaVersion":1,"sampleSize":23,"inputEncoding":"Auto","outputEncoding":"Auto",
             "outputEnding":"Auto","layoutFolder":"C:\\Test"}
            """);
        var profile = new SettingsProfile(Folder);
        var previous = profile.Read();
        Assert.True(previous.AutoApply);
        Assert.Equal(23, previous.SampleSize);
        Assert.Null(previous.PersonalItems);
        PersonalTerm[] names = [new("職員コード", PersonalCategory.Direct, MatchMode.Exact),
            new("電話", PersonalCategory.Direct, MatchMode.Partial)];
        var updated = previous with { AutoApply = false, PersonalItems = names, LayoutFolder = Folder };
        profile.Save(updated);
        var restored = profile.Read();
        Assert.False(restored.AutoApply);
        Assert.Equal(updated.PersonalItems, restored.PersonalItems);
        profile.Save(updated with { PersonalItems = [] });
        Assert.Empty(profile.Read().PersonalItems!);
    }

    [Fact]
    public void PersonalHeaderHintsAreIndependentOfExactMatches()
    {
        var matcher = new PersonalNames(PersonalNames.Defaults);
        Assert.True(matcher.Matches("配送先_住所２"));
        Assert.True(matcher.Matches("本人ﾌﾘｶﾞﾅ"));
        Assert.False(matcher.Matches("注文金額"));
        Assert.False(matcher.Matches("商品名"));
        Assert.False(new PersonalNames([]).Matches("氏名"));
        var email = new PersonalTerm("E-mail", PersonalCategory.Direct, MatchMode.Exact);
        Assert.True(new PersonalNames([email]).Matches("Ｅ－Ｍａｉｌ"));
        Assert.False(new PersonalNames([email]).Matches("work_email"));
        Assert.Throws<UserError>(() => new PersonalNames([email, email with { Name = "E-MAIL" }]));
        Assert.Throws<UserError>(() => new PersonalNames([email with { Name = " " }]));
        Assert.Throws<UserError>(() => new PersonalNames([null!]));
        Assert.Throws<UserError>(() => new PersonalNames([email with { Name = null! }]));
    }

    [Fact]
    public void DefaultLabelsMatchTheirOriginalCategoryIncludingOverlaps()
    {
        var list = PersonalNames.Defaults;
        Assert.Equal(67, list.Length);
        Assert.Equal(25, list.Count(t => t.Category == PersonalCategory.Direct));
        Assert.Equal(22, list.Count(t => t.Category == PersonalCategory.Indirect));
        Assert.Equal(20, list.Count(t => t.Category == PersonalCategory.Sensitive));
        Assert.Equal(["氏", "名", "姓", "名前"], list.Where(t => t.Match == MatchMode.Exact).Select(t => t.Name));
        var matcher = new PersonalNames(list);
        foreach (var entry in list) Assert.Equal(entry.Category, matcher.Find(entry.Name)?.Category);
        Assert.Equal(PersonalCategory.Sensitive, matcher.Find("年末課税額")?.Category);
        Assert.Equal(PersonalCategory.Indirect, matcher.Find("総務課")?.Category);
        var first = new PersonalTerm("AB", PersonalCategory.Direct, MatchMode.Partial);
        var second = new PersonalTerm("BC", PersonalCategory.Sensitive, MatchMode.Partial);
        Assert.Equal(first, new PersonalNames([first, second]).Find("ABC"));
        Assert.Equal(second, new PersonalNames([second, first]).Find("ABC"));
    }

    [Fact]
    public void PreferencesRoundTrip()
    {
        var profile = new SettingsProfile(Folder);
        var settings = Preferences.Default with { LayoutFolder = Folder, SampleSize = 123, OutputEncoding = CsvEncoding.Cp932 };
        profile.Save(settings);
        var actual = profile.Read();
        Assert.Equal(settings, actual with { PersonalItems = null });
        Assert.Equal(PersonalNames.Defaults, actual.PersonalItems);
        Assert.Throws<UserError>(() => profile.Save(settings with { SampleSize = 0 }));
        Assert.Equal(settings, profile.Read() with { PersonalItems = null });
    }

    [Fact]
    public void PortableSettingsOverrideProfileUseRelativeFoldersAndNeverPersistAbsolutePaths()
    {
        var app = Directory.CreateDirectory(FileAt("app")).FullName;
        var user = new SettingsProfile(Folder);
        user.Save(user.Defaults with { SampleSize = 7 });
        var before = new SettingsProfile(Folder, app);
        Assert.False(before.Portable);
        Assert.Equal(7, before.Read().SampleSize);
        File.WriteAllText(Path.Combine(app, "setting.json"), """{"schemaVersion":1,"sampleSize":123,"layoutFolder":"rules"}""");
        var portable = new SettingsProfile(Folder, app);
        Assert.True(portable.Portable);
        Assert.Equal(123, portable.Read().SampleSize);
        Assert.Equal(Path.Combine(app, "rules"), portable.Read().LayoutFolder);
        Assert.Equal(7, before.Read().SampleSize);
        var terms = PersonalNames.Defaults.Reverse().ToArray();
        portable.Save(portable.Read() with { PersonalItems = terms });
        Assert.Equal(terms, portable.Read().PersonalItems);
        var json = File.ReadAllText(portable.ConfigPath);
        Assert.DoesNotContain("personal", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("職員番号", json);
        Assert.DoesNotContain(Path.GetFileName(Folder), json);
        Assert.Equal(7, user.Read().SampleSize);
        File.WriteAllText(portable.ConfigPath, "{");
        Assert.Throws<UserError>(portable.Read);
    }

    [Fact]
    public void LegacyHeadersMigrateToSeparateDocumentWithoutChangingTheirBehavior()
    {
        File.WriteAllText(FileAt("settings.json"), """
            {"schemaVersion":1,"personalHeaders":["給与額","職員コード","氏"],"autoApply":false}
            """);
        var profile = new SettingsProfile(Folder);
        var previous = profile.Read();
        Assert.False(previous.AutoApply);
        Assert.Equal(PersonalCategory.Sensitive, previous.PersonalItems![0].Category);
        Assert.All(previous.PersonalItems, t => Assert.Equal(MatchMode.Partial, t.Match));
        profile.Save(previous);
        Assert.Equal(previous.PersonalItems, PersonalDictionary.Import(profile.TermsPath));
        Assert.DoesNotContain("職員コード", File.ReadAllText(profile.ConfigPath));
        Assert.Equal(previous.PersonalItems, profile.Read().PersonalItems);
    }

    [Theory]
    [InlineData("""{"schemaVersion":1,"items":[null]}""")]
    [InlineData("""{"schemaVersion":2,"items":[]}""")]
    [InlineData("""{"schemaVersion":1,"items":[{"name":"X","match":"Partial","category":"Unknown"}]}""")]
    [InlineData("""{"schemaVersion":1,"items":[],"unexpected":1}""")]
    [InlineData("""{"schemaVersion":1,"items":[{"name":"X","match":"Exact"}]}""")]
    public void InvalidDictionaryIsRejectedBeforeReplacement(string json)
    {
        var profile = new SettingsProfile(Folder);
        profile.Save(profile.Defaults);
        File.WriteAllText(FileAt("import.json"), json);
        Assert.Throws<UserError>(() => PersonalDictionary.Import(FileAt("import.json")));
        Assert.Equal(PersonalNames.Defaults, profile.Read().PersonalItems);
    }

    [Fact]
    public void InvalidGeneralSettingsNeverReplaceAValidCustomDictionaryOnStartup()
    {
        var profile = new SettingsProfile(Folder);
        PersonalTerm[] custom = [new("部署内ID", PersonalCategory.Direct, MatchMode.Exact)];
        profile.Save(profile.Defaults with { PersonalItems = custom });
        File.WriteAllText(profile.ConfigPath, "{");
        var warnings = new List<string>();
        var recovered = profile.Read(warnings.Add);
        Assert.Single(warnings);
        Assert.False(recovered.AutoApply);
        Assert.Equal(custom, recovered.PersonalItems);
        Assert.Equal("{", File.ReadAllText(profile.ConfigPath));
    }

    [Fact]
    public void StartupUsesPortableGeneralSettingsWhenTheDictionaryIsCorrupt()
    {
        File.WriteAllText(FileAt("setting.json"), """{"schemaVersion":1,"sampleSize":33,"outputEnding":"Lf"}""");
        File.WriteAllText(FileAt("personal-items.json"), """{"schemaVersion":1,"items":null}""");
        var profile = new SettingsProfile(FileAt("alternate"), Folder);
        Assert.Throws<UserError>(profile.Read);
        var warnings = new List<string>();
        var settings = profile.Read(warnings.Add);
        Assert.Single(warnings);
        Assert.Equal(33, settings.SampleSize);
        Assert.Equal(LineEnding.Lf, settings.OutputEnding);
        Assert.False(settings.AutoApply);
        Assert.Null(settings.PersonalItems);
        Assert.Empty(new LayoutStore(settings.LayoutFolder).Read().Layouts);
        Assert.False(Directory.Exists(settings.LayoutFolder));
    }

    [Fact]
    public void PresetStoredInV02MigratesButAnIntentionallyEmptyListStaysEmpty()
    {
        var profile = new SettingsProfile(Folder);
        File.WriteAllText(FileAt("settings.json"), """
            {"schemaVersion":1,"personalHeaders":["氏名","名前","姓","生年月日","誕生日","フリガナ","ふりがな","カナ氏名",
            "住所","所在地","郵便番号","電話","携帯","FAX","メール","マイナンバー","個人番号","口座番号",
            "カード番号","会員番号","顧客番号","社員番号","name","address","email","phone","tel","birthday","date of birth","postcode"]}
            """);
        Assert.Null(profile.Read().PersonalItems);
        File.WriteAllText(FileAt("settings.json"), """{"schemaVersion":1,"personalHeaders":[]}""");
        Assert.Empty(profile.Read().PersonalItems!);
    }

    [Fact]
    public void ReadOnlyDistributionLoadsButCannotBeOverwritten()
    {
        var user = new SettingsProfile(Folder);
        user.Save(user.Defaults);
        var profile = new SettingsProfile(FileAt("elsewhere"), Folder);
        File.SetAttributes(profile.TermsPath, FileAttributes.ReadOnly);
        try
        {
            Assert.True(profile.Portable);
            Assert.Throws<UserError>(() => profile.Save(profile.Defaults with { SampleSize = 10 }));
            Assert.Equal(50, profile.Read().SampleSize);
        }
        finally { File.SetAttributes(profile.TermsPath, FileAttributes.Normal); }
    }
}
