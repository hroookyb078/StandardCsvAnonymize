using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.Tests;

public sealed class WorkspaceTests : FileTests
{
    [Fact]
    public void EditingALayoutTargetsTheOriginalIndexAndPreservesApprovals()
    {
        string[] headers = ["番号", "区分", "番号", "予備"];
        var original = Mapping.Create("取引一覧", headers, [
            new("番号", new(Method.FixedValue, new(Value: "ﾃｽﾄ"), "元の値"), Origin.Manual),
            new("区分", new(Method.Keep, new()), Origin.Manual),
            new("番号", new(Method.Blank, new()), Origin.Candidate),
            new("予備", Rule.Unset, Origin.Manual)
        ]) with { SavedAt = DateTimeOffset.UnixEpoch };
        var store = new LayoutStore(Folder);
        store.Save(original);
        var replacement = new Rule(Method.HmacSha256, new(Hmac: new(HmacFormat.Letters, 24)), "照合用");
        var changed = original.EditColumn(2, replacement);
        Assert.NotSame(original.Columns, changed.Columns);
        Assert.Equal(Method.Blank, original.Columns[2].Method);
        Assert.Equal(original.Id, changed.Id);
        Assert.Equal(original.Name, changed.Name);
        Assert.Equal(original.SchemaVersion, changed.SchemaVersion);
        Assert.True(changed.SavedAt > original.SavedAt);
        Assert.True(changed.Matches(headers));
        foreach (int i in new[] { 0, 1, 3 }) Assert.Equal(original.Columns[i], changed.Columns[i]);
        store.Save(changed, original);
        var saved = Assert.Single(store.Read().Layouts);
        var plan = Mapping.Apply(saved, headers);
        Assert.Equal(replacement, plan[2].Rule);
        Assert.Equal(Origin.Candidate, plan[2].Origin);
        Assert.Equal(Origin.Manual, plan[3].Origin);
        Assert.Throws<UserError>(() => Mapping.Validate(headers, plan));
        Assert.Throws<UserError>(() => store.Save(original.EditColumn(0, Rule.Unset), original));
        Assert.Equal(saved.Columns, Assert.Single(store.Read().Layouts).Columns);

        var reset = saved.EditColumn(2, Rule.Unset with { Reason = "後で検討" });
        store.Save(reset, saved);
        var cleared = Assert.Single(store.Read().Layouts).Columns[2];
        Assert.Equal(Method.Unset, cleared.Method);
        Assert.Null(cleared.RequiresApproval);
        Assert.Equal("後で検討", cleared.Reason);
        Assert.Equal(Rule.Unset.Parameters, cleared.Parameters);
    }

    [Fact]
    public void InvalidEditsLeaveTheOriginalLayoutUntouched()
    {
        var original = Mapping.Create("途中", ["メモ"], Mapping.Empty(["メモ"]));
        Assert.Throws<UserError>(() => original.EditColumn(-1, Rule.Unset));
        Assert.Throws<UserError>(() => original.EditColumn(1, Rule.Unset));
        Assert.Throws<UserError>(() => original.EditColumn(0, new(Method.Unset, new(Value: "残存"))));
        Assert.Throws<UserError>(() => original.EditColumn(0, new(Method.Keep, new(), "制御\0文字")));
        Assert.Throws<UserError>(() => original.EditColumn(0, new(Method.RegexReplace, new(Pattern: "(", Replacement: ""))));
        Assert.Throws<UserError>(() => original.EditColumn(0, new(Method.HmacSha256, new(Hmac: new(HmacFormat.Letters, 65)))));
        Assert.Equal(Rule.Unset, original.Columns[0].ToRule());
    }

    [Fact]
    public void LayoutCanRoundTripUnsetAndUnapprovedRulesButCsvAlwaysRequiresConfirmation()
    {
        string input = FileAt("source.csv"), output = FileAt("output.csv");
        File.WriteAllText(input, "社員番号,氏名,住所\n001,架空,例\n");
        var data = CsvService.Inspect(input);
        var store = new LayoutStore(Folder);
        var plan = Mapping.Empty(data.Headers);
        var empty = Mapping.Create("作業中", data.Headers, plan);
        store.Save(empty);
        Assert.Equal(plan, Mapping.Apply(Assert.Single(store.Read().Layouts), data.Headers));
        Assert.Throws<UserError>(() => CsvService.Export(data, plan, new(output)));
        Assert.False(File.Exists(output));

        plan[0] = new(data.Headers[0], new(Method.Keep, new()), Origin.Candidate);
        plan[1] = new(data.Headers[1], new(Method.Blank, new()), Origin.Manual);
        var updated = Mapping.Create(empty.Name, data.Headers, plan, empty.Id);
        store.Save(updated, empty);
        string export = FileAt("share.json");
        store.Export(Assert.Single(store.Read().Layouts), new(export), false);
        var recovered = LayoutStore.Import(export);
        var restored = Mapping.Apply(recovered, data.Headers);
        Assert.Equal([Origin.Candidate, Origin.Exact, Origin.Manual], restored.Select(a => a.Origin));
        Assert.Equal([Method.Keep, Method.Blank, Method.Unset], restored.Select(a => a.Rule.Method));
        Assert.Throws<UserError>(() => CsvService.Export(data, restored, new(output)));
        restored[2] = new(data.Headers[2], new(Method.Blank, new()), Origin.Manual);
        Assert.Throws<UserError>(() => CsvService.Export(data, restored, new(output)));
        Assert.False(File.Exists(output));
        restored[0] = restored[0].Approve();
        CsvService.Export(data, restored, new(output));
        Assert.Equal(["001", "", ""], Assert.Single(CsvService.Inspect(output).Sample));

        var reordered = Mapping.Apply(recovered, ["氏名", "住所", "社員番号"]);
        Assert.Equal([Origin.Candidate, Origin.New, Origin.Candidate], reordered.Select(x => x.Origin));
        Assert.Equal(Rule.Unset, reordered[1].Rule);
        Assert.Throws<UserError>(() => Mapping.Validate(reordered.Select(x => x.Header).ToArray(),
            reordered.Select(x => x.Approve()).ToArray()));
    }

    [Fact]
    public void IncompleteLayoutsDoNotBypassValidation()
    {
        string[] headers = ["連絡先"];
        var empty = Mapping.Create("途中", headers, Mapping.Empty(headers));
        foreach (var column in new[]
        {
            new Column(0, "連絡先", Method.Unset, new(Value: "不可")),
            new Column(0, "連絡先", Method.Unset, new(), true),
            new Column(0, "連絡先", Method.FixedDate, new(Value: "invalid"), true),
            new Column(0, "連絡先", Method.Unset, null!),
            new Column(0, " ", Method.Unset, new())
        })
            Assert.Throws<UserError>(() => (empty with { Columns = [column] }).Validate());
        Assert.Throws<UserError>(() => Mapping.Create("途中", headers, Mapping.Empty(["異なる"])));
        Assert.Throws<UserError>(() => Mapping.Create("途中", headers, []));
    }

    [Fact]
    public void ExistingCompleteLayoutsDoNotNeedNewJsonFields()
    {
        var layout = Mapping.Create("確認", ["氏名"], [new("氏名", new(Method.Blank, new()), Origin.Manual)]);
        var path = FileAt("complete.json");
        new LayoutStore(Folder).Export(layout, new(path), false);
        Assert.DoesNotContain("requiresApproval", File.ReadAllText(path));
        Assert.Equal(Origin.Exact, Assert.Single(Mapping.Apply(LayoutStore.Import(path), ["氏名"])).Origin);
    }

    [Fact]
    public void FourthCategoryCanBeSavedAndSharedWithTheOriginalSet()
    {
        var terms = PersonalNames.Defaults.Append(new("自由記入", PersonalCategory.Caution, MatchMode.Exact)).ToArray();
        var profile = new SettingsProfile(Folder);
        profile.Save(profile.Defaults with { PersonalItems = terms });
        var saved = profile.Read();
        Assert.Equal(terms, saved.PersonalItems);
        var target = FileAt("terms.json");
        PersonalDictionary.Export(saved.PersonalItems!, new(target), false);
        var names = new PersonalNames(PersonalDictionary.Import(target));
        Assert.Equal(PersonalCategory.Caution, names.Find("自由記入")?.Category);
        Assert.Null(names.Find("自由記入欄"));
        Assert.Equal(PersonalCategory.Indirect, names.Find("年齢")?.Category);
        Assert.Equal(PersonalCategory.Sensitive, names.Find("口座番号")?.Category);
        Assert.Equal(PersonalCategory.Direct, names.Find("社員番号")?.Category);
    }

    [Fact]
    public void FolderViewListsOneLevelFoldersFirstWithoutReadingFilesOrCreatingAnything()
    {
        var child = Directory.CreateDirectory(FileAt("child")).FullName;
        var nested = Path.Combine(child, "data.csv");
        File.WriteAllText(nested, "test");
        File.WriteAllText(FileAt("c.csv.exe"), "not a csv");
        File.WriteAllText(FileAt("a.txt"), "test");
        using var exclusive = File.Open(FileAt("b.CSV"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var entries = FolderCatalog.List(Folder);
        Assert.Equal(["child", "a.txt", "b.CSV", "c.csv.exe"], entries.Select(e => e.Name));
        Assert.Equal([true, false, true, false], entries.Select(e => e.CanOpen));
        Assert.Equal(child, entries[0].FullPath);
        Assert.Equal(nested, Assert.Single(FolderCatalog.List(child)).FullPath);
        FolderCatalog.CheckEntry(Folder, nested);
        Assert.Throws<IOException>(() => FolderCatalog.CheckEntry(child, FileAt("a.txt")));
        Assert.Equal(4, Directory.EnumerateFileSystemEntries(Folder).Count());
        Assert.Throws<OperationCanceledException>(() => FolderCatalog.List(Folder, new(true)));
        Assert.Throws<DirectoryNotFoundException>(() => FolderCatalog.List(FileAt("missing")));
        Assert.False(Directory.Exists(FileAt("missing")));
    }
}
