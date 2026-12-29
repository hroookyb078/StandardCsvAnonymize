using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.Tests;

public sealed class ManagementTests : FileTests
{
    private static readonly RuleEdit Preserve = new(Rule.Unset, false, false);

    private static MaskingGroup Sample(string name = "共通") => MaskingGroup.Create(name) with
    {
        Entries =
        [
            new("番号", Method.Keep, new(), "内部用"),
            new("氏名", Method.FixedValue, new(Value: "ｻﾝﾌﾟﾙ"), "置換", HeaderMatch.Contains),
            new("番号", Method.HmacSha256, new(), "以前の形式", HeaderMatch.Suffix),
            new("表示名", Method.Blank, new(), Match: HeaderMatch.Prefix)
        ]
    };

    private static Layout SampleLayout(string name) => Mapping.Create(name, ["項目"], Mapping.Empty(["項目"]));

    [Theory]
    [InlineData(HeaderMatch.Exact)]
    [InlineData(HeaderMatch.Prefix)]
    [InlineData(HeaderMatch.Suffix)]
    [InlineData(HeaderMatch.Contains)]
    public void MatchOnlyChangesRetainOtherFieldsOrderAndFileFormat(HeaderMatch match)
    {
        var group = Sample();
        var entries = group.Entries;
        var edited = group.EditEntries([entries[3], entries[1]], Preserve, match);
        Assert.Equal([entries[0], entries[1] with { Match = match }, entries[2], entries[3] with { Match = match }], edited.Entries);
        Assert.Same(edited, edited.EditEntries([edited.Entries[1], edited.Entries[3]], Preserve, match));
        var store = new GroupStore(Folder);
        store.Save(group);
        store.Save(edited, group);
        Assert.Equal(edited.Entries, store.Read(group.Name).Entries);
    }

    [Fact]
    public void MatchAndRuleChangesAreIndependentAndRejectBothTypesOfDuplicate()
    {
        var group = Sample();
        var rows = group.Entries;
        var edit = new RuleEdit(new Rule(Method.ReplaceDigits, new("#"), "共通"), true, true);
        var result = group.EditEntries([rows[1], rows[2]], edit, HeaderMatch.Prefix);
        Assert.All(result.Entries[1..3], row =>
        {
            Assert.Equal(HeaderMatch.Prefix, row.Match);
            Assert.Equal(edit.Value, row.ToRule());
        });
        Assert.Throws<UserError>(() => group.EditEntries([rows[0], rows[2]], edit, HeaderMatch.Contains));
        Assert.Throws<UserError>(() => group.EditEntries([rows[0], rows[1]], edit, HeaderMatch.Suffix));
        Assert.Throws<UserError>(() => group.EditEntries([rows[1]], Preserve, (HeaderMatch)99));
        Assert.Equal(Sample().Entries, group.Entries);
    }

    [Fact]
    public void RemovingConditionsUsesTheWholeOriginalAndDoesNotDropOtherMatches()
    {
        var group = Sample();
        var rows = group.Entries;
        var result = group.RemoveEntries([rows[3], rows[0]]);
        Assert.Equal([rows[1], rows[2]], result.Entries);
        Assert.Empty(result.RemoveEntries(result.Entries).Entries);
        Assert.Throws<UserError>(() => group.RemoveEntries([]));
        Assert.Throws<UserError>(() => group.RemoveEntries([rows[2], rows[2]]));
        Assert.Throws<UserError>(() => group.RemoveEntries([rows[2], rows[1] with { Reason = "変更" }]));
        Assert.Equal(4, rows.Length);
    }

    [Fact]
    public void LayoutBatchPreflightsAllFilesAndSkipsUnselectedOnSuccess()
    {
        var store = new LayoutStore(Folder);
        var a = SampleLayout("A");
        var b = SampleLayout("B");
        var c = SampleLayout("C");
        foreach (var item in new[] { a, b, c }) store.Save(item);
        var newer = b with { Name = "変更済み" };
        store.Save(newer, b);
        var removed = new List<Layout>();
        Assert.Throws<UserError>(() => store.DeleteMany([a, b], removed.Add));
        Assert.Throws<UserError>(() => store.DeleteMany([a, a], removed.Add));
        Assert.Empty(removed);
        Assert.Equal(3, store.Read().Layouts.Length);
        store.DeleteMany([a, newer], removed.Add);
        Assert.Equal([a, newer], removed);
        Assert.Equal(c.Id, Assert.Single(store.Read().Layouts).Id);
        Assert.Equal(FileAt($"{c.Id:N}.layout.json"), store.ManagedPath(c.Id));
    }

    [Fact]
    public void DictionaryBatchProtectsChangedOrReadOnlyFilesBeforeDeletingAnything()
    {
        var store = new GroupStore(Folder);
        foreach (string name in new[] { "A", "B", "C" }) store.Save(Sample(name));
        var files = store.Catalog();
        var second = store.Read("B");
        var removed = new List<GroupFile>();
        string path = store.ManagedPath("B");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try { Assert.Throws<UserError>(() => store.DeleteMany(files, second, removed.Add)); }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
        store.Save(second.RemoveEntry(second.Entries[0]), second);
        Assert.Throws<UserError>(() => store.DeleteMany(files, null, removed.Add));
        Assert.Throws<UserError>(() => store.DeleteMany(files, second, removed.Add));
        Assert.Empty(removed);
        Assert.Equal(3, store.Names().Length);
        store.DeleteMany([files[2], files[0]], null, removed.Add);
        Assert.Equal([files[2], files[0]], removed);
        Assert.Equal(["B"], store.Names());
        Assert.Single(Directory.GetFiles(Folder));
    }

    [Fact]
    public void LayoutDeletionReportsOnlyCompletedFilesIfTheNextFileChanges()
    {
        var store = new LayoutStore(Folder);
        var a = SampleLayout("A");
        var b = SampleLayout("B");
        store.Save(a);
        store.Save(b);
        string path = store.ManagedPath(b.Id);
        var removed = new List<Layout>();
        Assert.Throws<UserError>(() => store.DeleteMany([a, b], item =>
        {
            removed.Add(item);
            File.AppendAllText(path, " ");
        }));
        Assert.Equal(a, Assert.Single(removed));
        Assert.Equal(b.Id, Assert.Single(store.Read().Layouts).Id);
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("other:stream")]
    [InlineData("CON")]
    [InlineData("a/b")]
    public void RejectUnsafeShellTargets(string name)
    {
        var store = new GroupStore(Folder);
        Assert.Throws<UserError>(() => store.ManagedPath(name));
    }

    [Fact]
    public void FileActionsUseFullJsonPathsWithoutParsingPunctuation()
    {
        var store = new GroupStore(Folder);
        const string name = "A & B (共同) #1";
        store.Save(Sample(name));
        Assert.Equal(FileAt(name + GroupStore.Extension), store.ManagedPath(name));
        File.Delete(store.ManagedPath(name));
        Assert.Throws<FileNotFoundException>(() => store.ManagedPath(name));
    }
}
