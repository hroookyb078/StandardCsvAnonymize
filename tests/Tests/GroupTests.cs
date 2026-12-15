using System.Text.Json;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.Tests;

public sealed class GroupTests : FileTests
{
    private static Assignment Setting(string header, Method method = Method.Blank, Origin origin = Origin.Manual) =>
        new(header, new(method, new()), origin);
    private static int? NoConflict(GroupConflict _) => throw new InvalidOperationException("Unexpected conflict");

    private static MaskingGroup Example() => MaskingGroup.Create("共通設定").Merge(
        [Setting("氏名"), Setting("ID", Method.Keep), Setting("社員番号", Method.HmacSha256)], NoConflict)!;

    [Fact]
    public void HeaderLookupIsExactAndIndependentOfFileAndOrder()
    {
        string[] headers = ["ID", "氏名 ", "社員番号", "id", "ＩＤ", "氏名", "備考"];
        var group = Example();
        Assert.Equal(new GroupMatch(3, 1, 0), group.Match(headers));
        var before = Mapping.Empty(headers);
        var after = group.Apply(before, NoConflict)!;
        Assert.Equal([Method.Keep, Method.Unset, Method.HmacSha256, Method.Unset, Method.Unset, Method.Blank, Method.Unset],
            after.Select(x => x.Rule.Method));
        Assert.Equal(headers, after.Select(x => x.Header));
        Assert.All(before, x => Assert.Equal(Rule.Unset, x.Rule));
        Assert.Equal(3, after.Count(a => a.Origin == Origin.Group));
        Assert.Equal(after, group.Apply(after, NoConflict));
        Assert.Throws<UserError>(() => Mapping.Validate(headers, after));
    }

    [Fact]
    public void ApplyingToDuplicateColumnsOffersSeparateChoicesAndNeverPartiallyCommits()
    {
        var group = Example();
        var original = Mapping.Empty(["社員番号", "氏名", "氏名", "ID"]);
        Assert.Equal(new GroupMatch(4, 1, 2), group.Match(original.Select(x => x.Header)));
        var choices = new Queue<int?>([1, null]);
        Assert.Null(group.Apply(original, conflict =>
        {
            Assert.Equal("氏名", conflict.Header);
            Assert.Equal(Rule.Unset, conflict.Options[0].Rule);
            Assert.Equal(Method.Blank, conflict.Options[1].Rule.Method);
            return choices.Dequeue();
        }));
        Assert.Empty(choices);
        Assert.All(original, x => Assert.Equal(Rule.Unset, x.Rule));
        choices = new([0, 1]);
        var accepted = group.Apply(original, _ => choices.Dequeue())!;
        Assert.Equal([Method.HmacSha256, Method.Unset, Method.Blank, Method.Keep],
            accepted.Select(x => x.Rule.Method));
        Assert.Throws<UserError>(() => group.Apply(original, _ => 2));
    }

    [Fact]
    public void ApplyingDoesNotOverwriteAnExistingRuleWithoutAnExplicitChoice()
    {
        var group = Example();
        Assignment[] original = [Setting("ID"), Setting("氏名", Method.Keep), Setting("その他")];
        var actual = group.Apply(original, c => c.Header == "ID" ? 0 : 1)!;
        Assert.Equal(original[0], actual[0]);
        Assert.Equal(Setting("氏名", Method.Blank, Origin.Group), actual[1]);
        Assert.Equal(original[2], actual[2]);
        Assert.Equal(Origin.Group, group.Apply([Setting("氏名", Method.Blank, Origin.Candidate)], NoConflict)![0].Origin);
    }

    [Fact]
    public void MergeSkipsPendingFieldsKeepsUnrelatedEntriesAndOffersDistinctRulesOnly()
    {
        var group = Example();
        var replacement = new Rule(Method.FixedValue, new(Value: "ﾃｽﾄ"));
        Assignment[] updates =
        [
            Setting("未設定", Method.Unset), Setting("未承認", Method.Keep, Origin.Candidate),
            Setting("重複", Method.Unset, Origin.Conflict), Setting("ID", Method.Blank, Origin.Candidate),
            Setting("氏名"), Setting("氏名", Method.Keep), new("氏名", replacement, Origin.Manual),
            new("氏名", replacement, Origin.Manual), Setting("住所"), Setting("住所")
        ];
        Assert.Null(group.Merge(updates, _ => null));
        Assert.Equal(3, group.Entries.Length);
        Assert.Same(group, group.Merge(updates[..^2], _ => 0));
        var result = group.Merge(updates, c =>
        {
            Assert.Equal("氏名", c.Header);
            Assert.Equal([Method.Blank, Method.Keep, Method.FixedValue], c.Options.Select(x => x.Rule.Method));
            Assert.Contains("7 列目", c.Options[2].Source);
            return 2;
        })!;
        Assert.Equal(["氏名", "ID", "社員番号", "住所"], result.Entries.Select(x => x.Header));
        Assert.Equal(replacement, result.Entries[0].ToRule());
        Assert.Equal(group.Entries[1], result.Entries[1]);
        Assert.Equal(group.Entries[2], result.Entries[2]);
        Assert.Equal(Method.Blank, group.Entries[0].Method);
        Assert.Throws<UserError>(() => group.Merge(updates, _ => 3));
    }

    [Fact]
    public void NewGroupResolvesDifferentRulesOnDuplicateHeaders()
    {
        var empty = MaskingGroup.Create("新規");
        Assignment[] duplicates = [Setting("氏名"), Setting("氏名", Method.Keep)];
        Assert.Null(empty.Merge(duplicates, _ => null));
        var saved = empty.Merge(duplicates, c =>
        {
            Assert.Contains("1 列目", c.Options[0].Source);
            Assert.Contains("2 列目", c.Options[1].Source);
            return 1;
        });
        Assert.Equal(Method.Keep, Assert.Single(saved!.Entries).Method);
        Assert.Empty(empty.Entries);
    }

    [Fact]
    public void StoredGroupIsSeparateFromLayoutsAndContainsOnlyShareableFields()
    {
        var folder = FileAt("layouts");
        var store = new GroupStore(folder);
        var layouts = new LayoutStore(folder);
        Assert.Empty(store.Names());
        Assert.False(Directory.Exists(folder));
        var original = Example();
        store.Save(original);
        var empty = MaskingGroup.Create("空");
        store.Save(empty);
        Assert.Empty(store.Read(empty.Name).Entries);
        var layout = Mapping.Create("同居", ["氏名"], [Setting("氏名")]);
        layouts.Save(layout);
        Assert.Equal(2, store.Names().Length);
        Assert.Equal(layout.Id, Assert.Single(layouts.Read().Layouts).Id);
        Assert.Equal(0, layouts.Read().Unreadable);
        var path = Path.Combine(folder, original.Name + GroupStore.Extension);
        var json = File.ReadAllText(path);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(["schemaVersion", "name", "savedAt", "entries"], doc.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.All(doc.RootElement.GetProperty("entries").EnumerateArray(),
            e => Assert.Equal(["header", "method", "parameters"], e.EnumerateObject().Select(p => p.Name)));
        Assert.Empty(doc.RootElement.GetProperty("entries")[2].GetProperty("parameters").EnumerateObject());
        Assert.DoesNotContain(folder, json, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(original.Entries, store.Read(original.Name).Entries);
        Assert.Throws<UserError>(() => layouts.Export(layout, new(path), true));
        Assert.Throws<UserError>(() => PersonalDictionary.Export(PersonalNames.Defaults, new(path), true));
        Assert.Throws<UserError>(() => LayoutStore.Import(path));
        Assert.Equal(json, File.ReadAllText(path));
    }

    [Fact]
    public void ExistingLockFilesAreNeverDeletedOrReused()
    {
        string groupLock = FileAt(".standardcsv-group.lock");
        string layoutLock = FileAt(".standardcsv.lock");
        string settingsLock = FileAt(".standardcsv-settings.lock");
        File.WriteAllText(groupLock, "locked");
        File.WriteAllText(layoutLock, "locked");
        File.WriteAllText(settingsLock, "locked");
        Assert.Throws<UserError>(() => new GroupStore(Folder).Save(Example()));
        Assert.Throws<UserError>(() => new LayoutStore(Folder).Save(Mapping.Create("共有", ["氏名"], [Setting("氏名")])));
        Assert.Equal("locked", File.ReadAllText(groupLock));
        Assert.Equal("locked", File.ReadAllText(layoutLock));
        var profile = new SettingsProfile(Folder);
        Assert.Throws<UserError>(() => profile.Save(profile.Defaults));
        Assert.Equal("locked", File.ReadAllText(settingsLock));
        Assert.Empty(Directory.EnumerateFiles(Folder, "*.json"));
    }

    [Fact]
    public void StaleUpdatesAndUnconfirmedOverwritesFailWithoutChangingCurrentFile()
    {
        var store = new GroupStore(Folder);
        var original = Example();
        store.Save(original);
        var first = original.Merge([Setting("部署")], NoConflict)!;
        store.Save(first, original);
        var alternate = first.Merge([Setting("住所")], NoConflict)!;
        Assert.Throws<UserError>(() => store.Save(alternate));
        Assert.Throws<UserError>(() => store.CheckCurrent(original));
        Assert.Throws<UserError>(() => store.Save(alternate, original));
        Assert.Throws<UserError>(() => store.Save(alternate with { Name = "他" }, first));
        Assert.Equal(first.Entries, store.Read(first.Name).Entries);
        Assert.Single(Directory.EnumerateFiles(Folder));
    }

    [Theory]
    [InlineData("../test")]
    [InlineData(@"a\b")]
    [InlineData("test:stream")]
    [InlineData("a?b")]
    [InlineData("CON")]
    [InlineData("AUX.txt")]
    [InlineData("lpt1")]
    [InlineData("com².file")]
    [InlineData("folder.")]
    [InlineData(" name")]
    [InlineData("name ")]
    [InlineData("a\nb")]
    public void GroupNameMustBeASafeSingleFileName(string name)
    {
        var store = new GroupStore(Folder);
        Assert.Throws<UserError>(() => store.Save(MaskingGroup.Create(name)));
        Assert.Throws<UserError>(() => store.Read(name));
        Assert.Empty(Directory.EnumerateFiles(Folder));
    }

    [Fact]
    public void RejectMalformedOrAmbiguousDataBeforeUse()
    {
        var store = new GroupStore(Folder);
        var group = Example();
        foreach (var entries in new GroupEntry[][]
        {
            [new("", Method.Keep, new())], [new("氏名", Method.Unset, new())],
            [new("氏名", Method.HmacSha256, new(Value: "forbidden"))],
            [new("氏名", Method.FixedValue, new())], [group.Entries[0], group.Entries[0]],
            [new("氏名", Method.Blank, null!)], [null!]
        })
            Assert.Throws<UserError>(() => store.Save(group with { Entries = entries }));
        Assert.Throws<UserError>(() => store.Save(group with { SchemaVersion = 2 }));
        store.Save(group);
        string path = FileAt(group.Name + GroupStore.Extension);
        var valid = File.ReadAllText(path);
        File.WriteAllText(FileAt("別名" + GroupStore.Extension), valid);
        Assert.Throws<UserError>(() => store.Read("別名"));
        foreach (string broken in new[] { "null", "{", valid.Insert(1, "\"path\":\"x\","),
            valid.Insert(1, "\"schemaVersion\":1,"), valid.Replace("HmacSha256", "Unknown") })
        {
            File.WriteAllText(path, broken);
            Assert.Throws<UserError>(() => store.Read(group.Name));
        }
    }
}
