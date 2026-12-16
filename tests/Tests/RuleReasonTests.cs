using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.Tests;

public sealed class RuleReasonTests : FileTests
{
    private const string Reason = "照合に不要な項目を削除\r\nテスト用・ﾒﾓ\t②";
    private static Assignment Field(string header, string? why, Method method = Method.Blank, Origin source = Origin.Manual) =>
        new(header, new(method, new(), why), source);
    private static RuleChoice? NoChoice(GroupConflict _) => throw new InvalidOperationException("Unexpected conflict");

    [Fact]
    public void LayoutRetainsReasonsForPendingApprovedAndUnconfiguredFieldsWithoutChangingTheirState()
    {
        Assignment[] settings = [Field("項目", Reason), Field("確認", "承認待ち", Method.Keep, Origin.Candidate),
            Field("未定", "保留", Method.Unset), Field("既存", null, Method.Keep)];
        string[] headers = settings.Select(a => a.Header).ToArray();
        var original = Mapping.Create("途中保存", headers, settings);
        var store = new LayoutStore(Folder);
        store.Save(original);
        var layout = Assert.Single(store.Read().Layouts);
        Assert.Equal(original.Columns, layout.Columns);
        string path = FileAt("export.json");
        store.Export(layout, new(path), false);
        var imported = LayoutStore.Import(path);
        var plan = Mapping.Apply(imported, headers);
        Assert.Equal(settings.Select(x => x.Rule), plan.Select(x => x.Rule));
        Assert.Equal(Origin.Candidate, plan[1].Origin);
        Assert.NotNull(plan[2].Error);
        Assert.Throws<UserError>(() => Mapping.Validate(headers, plan));
        var moved = Mapping.Apply(imported, ["未定", "項目", "追加"]);
        Assert.Equal("保留", moved[0].Rule.Reason);
        Assert.Equal(Reason, moved[1].Rule.Reason);
        Assert.Equal(Origin.Candidate, moved[1].Origin);
        Assert.Null(moved[2].Rule.Reason);
    }

    [Fact]
    public void DictionaryPreservesConfirmedReasonsButNotFileNamesSamplesOrSessionKeys()
    {
        Assignment[] plan = [Field("項目", Reason), Field("識別子", "複数表の結合", Method.HmacSha256),
            Field("未設定", "未確定", Method.Unset), Field("候補", "未確定", Method.Keep, Origin.Candidate)];
        var dictionary = MaskingGroup.Create("共通").Merge(plan, NoChoice)!;
        var store = new GroupStore(Folder);
        store.Save(dictionary);
        var stored = store.Read(dictionary.Name);
        var path = FileAt("shared.json");
        store.Export(stored, new(path), false);
        var imported = GroupStore.Import(path);
        var restored = imported.Apply(Mapping.Empty(["識別子", "項目"]), NoChoice)!;
        Assert.Equal(plan[0].Rule, restored[1].Rule);
        Assert.Equal(plan[1].Rule, restored[0].Rule);
        var input = FileAt("source.csv");
        var output = FileAt("masked.csv");
        File.WriteAllText(input, "識別子,項目\nid-test,sample-value");
        using var key = new SessionKey();
        CsvService.Export(CsvService.Inspect(input), restored, new(output), key: key);
        var text = File.ReadAllText(path);
        Assert.DoesNotContain(Folder, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sample-value", text);
        Assert.DoesNotContain("未確定", text);
        Assert.DoesNotContain(key.Reveal(), text);
        Assert.DoesNotContain("照合", File.ReadAllText(output));
        Assert.DoesNotContain("複数表", File.ReadAllText(output));
        var row = Assert.Single(CsvService.Inspect(output).Sample);
        Assert.Equal(64, row[0].Length);
        Assert.Equal("", row[1]);
    }

    [Fact]
    public void EmptyReasonsAreOmittedAndOldFilesCanBeReadWithoutMigration()
    {
        var field = Field("ID", null);
        var legacy = Mapping.Create("既存", ["ID"], [field]);
        var path = FileAt("layout.json");
        new LayoutStore(Folder).Export(legacy, new(path), false);
        Assert.DoesNotContain("\"reason\"", File.ReadAllText(path));
        Assert.Null(Assert.Single(LayoutStore.Import(path).Columns).Reason);
        var dictionary = MaskingGroup.Create("旧版").Merge([field], NoChoice)!;
        var store = new GroupStore(Folder);
        store.Save(dictionary);
        Assert.DoesNotContain("\"reason\"", File.ReadAllText(FileAt("旧版.group.json")));
        Assert.Null(Assert.Single(store.Read("旧版").Entries).Reason);
    }

    [Fact]
    public void RejectsMalformedOrExcessiveReasonsEvenInIncompleteLayouts()
    {
        string maximum = new('字', Rule.MaxReasonLength);
        Assert.Null(Field("項目", maximum).Error);
        foreach (var text in new[] { maximum + "字", "理由\0", "理由\u001b", "理由\u007f" })
        {
            Assert.NotNull(Field("項目", text).Error);
            Assert.Throws<UserError>(() => Mapping.Create("未設定", ["項目"], [Field("項目", text, Method.Unset)]));
            Assert.Throws<UserError>(() => MaskingGroup.Create("不正").Merge([Field("項目", text)], NoChoice));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void BatchApplyIncludesAlreadyAnsweredConflictsButNeverAffectsUnrelatedColumns(int selection)
    {
        var group = MaskingGroup.Create("共通").Merge([Field("A", "新"), Field("B", "新"), Field("C", "新")], NoChoice)!;
        Assignment[] before = [Field("A", "旧"), Field("A", "旧", Method.Unset), Field("B", "旧", Method.Keep),
            Field("C", null, Method.Unset), Field("D", "対象外")];
        int calls = 0;
        var after = group.Apply(before, conflict =>
        {
            Assert.Equal(3, conflict.Total);
            Assert.Equal(++calls, conflict.Position);
            Assert.True(conflict.HasSingleChange);
            return calls == 1 ? new(1 - selection) : new(selection, true);
        })!;
        Assert.Equal(2, calls);
        Assert.All(after[..3], a => Assert.Equal(selection == 0 ? "旧" : "新", a.Rule.Reason));
        Assert.Equal(selection == 0 ? Method.Unset : Method.Blank, after[1].Rule.Method);
        Assert.Equal("新", after[3].Rule.Reason);
        Assert.Equal(before[4], after[4]);
        Assert.Null(group.Apply(before, _ => null));
        Assert.All(before[..3], a => Assert.Equal("旧", a.Rule.Reason));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void BatchUpdateHandlesReasonOnlyConflictsAndStillAddsNewHeaders(int selection)
    {
        var group = MaskingGroup.Create("共通").Merge([Field("A", "旧"), Field("B", "旧"), Field("C", "旧")], NoChoice)!;
        Assignment[] current = [Field("A", "新"), Field("B", "新"), Field("C", null), Field("D", "追加")];
        int calls = 0;
        var updated = group.Merge(current, conflict =>
        {
            Assert.Equal(3, conflict.Total);
            Assert.Equal(++calls, conflict.Position);
            return calls == 1 ? new(1 - selection) : new(selection, true);
        })!;
        Assert.Equal(2, calls);
        Assert.Equal(selection == 0 ? new string?[] { "旧", "旧", "旧", "追加" } : ["新", "新", null, "追加"],
            updated.Entries.Select(x => x.Reason));
        Assert.Null(group.Merge(current, _ => null));
        Assert.All(group.Entries, x => Assert.Equal("旧", x.Reason));
    }

    [Fact]
    public void BatchNeverGuessesBetweenMultipleReplacementsOrNewDuplicateColumns()
    {
        var group = MaskingGroup.Create("共通").Merge([Field("A", "旧"), Field("B", "旧")], NoChoice)!;
        Assignment[] input = [Field("A", "新"), Field("B", "一"), Field("B", "二"), Field("C", "三"), Field("C", "四")];
        var updated = group.Merge(input, c => c.Header switch
        {
            "A" => new(1, true),
            "B" when c.HasPrevious && !c.HasSingleChange => new(2),
            "C" when !c.HasPrevious => new(1),
            _ => throw new InvalidOperationException()
        })!;
        Assert.Equal(["新", "二", "四"], updated.Entries.Select(a => a.Reason));
        Assert.Null(group.Merge(input, c => c.Header == "A" ? new(1, true) : null));
        Assert.Throws<UserError>(() => group.Merge(input, _ => new(1, true)));
        Assert.Throws<UserError>(() => group.Merge(input, _ => new(0, true)));
        Assert.Equal(["旧", "旧"], group.Entries.Select(a => a.Reason));
    }
}
