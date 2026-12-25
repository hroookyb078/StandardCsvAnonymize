using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.Tests;

public class BulkEditingTests : FileTests
{
    private static readonly Rule Keep = new(Method.Keep, new());
    private static readonly Rule Blank = new(Method.Blank, new());
    private static readonly Rule Fixed = new(Method.FixedValue, new(Value: "ｻﾝﾌﾟﾙ", ReplaceEmpty: true));
    private static readonly RuleEdit MethodOnly = new(Fixed, true, false);
    private static readonly RuleEdit ReasonOnly = new(Rule.Unset with { Reason = "一括変更" }, false, true);

    private static Layout Template() => Mapping.Create("見本", ["同名", "同名", "未設定", "同名"],
    [
        new("同名", Keep with { Reason = "前" }, Origin.Manual),
        new("同名", Fixed, Origin.Manual),
        new("未設定", Rule.Unset, Origin.New),
        new("同名", Blank with { Reason = "後" }, Origin.Candidate)
    ]);

    private static MaskingGroup Dictionary() => MaskingGroup.Create("見本") with
    {
        Entries =
        [
            new("同名", Method.Keep, new(), "前"),
            new("同名", Method.Blank, new(), Match: HeaderMatch.Prefix),
            new("同名", Method.HmacSha256, new(), "後", HeaderMatch.Contains)
        ]
    };

    [Fact]
    public void LayoutEditsUseOriginalPositionsAndNeverApproveCandidates()
    {
        var initial = Template();
        var edited = initial.EditColumns([3, 0, 2], MethodOnly);
        Assert.Equal(initial.Id, edited.Id);
        Assert.Equal(initial.Columns[1], edited.Columns[1]);
        Assert.Equal(Fixed with { Reason = "前" }, edited.Columns[0].ToRule());
        Assert.Equal(Fixed with { Reason = "後" }, edited.Columns[3].ToRule());
        Assert.Equal(Fixed, edited.Columns[2].ToRule());
        Assert.True(edited.Columns[3].RequiresApproval);
        Assert.Equal(Origin.Candidate, Mapping.Apply(edited, ["同名", "同名", "未設定", "同名"])[3].Origin);
        Assert.Same(edited, edited.EditColumns([0, 2], MethodOnly));
        var cleared = edited.EditColumns([3, 1], new(Rule.Unset, true, false));
        Assert.Null(cleared.Columns[3].RequiresApproval);
        Assert.Equal("後", cleared.Columns[3].Reason);
        Assert.Equal(Method.Blank, initial.Columns[3].Method);
    }

    [Fact]
    public void ReasonOnlyDoesNotReplaceMethodsParametersOrUnsetState()
    {
        var layout = Template();
        var updated = layout.EditColumns([0, 1, 2, 3], ReasonOnly);
        for (int i = 0; i < layout.Columns.Length; i++)
            Assert.Equal(layout.Columns[i] with { Reason = "一括変更" }, updated.Columns[i]);
        var group = Dictionary();
        var changed = group.EditEntries(group.Entries, ReasonOnly);
        for (int i = 0; i < group.Entries.Length; i++)
            Assert.Equal(group.Entries[i] with { Reason = "一括変更" }, changed.Entries[i]);
        Assert.Equal(group.Entries[1], changed.EditEntries([changed.Entries[1]],
            new(Rule.Unset, false, true)).Entries[1]);
    }

    [Fact]
    public void DictionaryEditsPreserveMatchingConditionsAndIndividualReasons()
    {
        var group = Dictionary();
        var selected = new[] { group.Entries[2], group.Entries[0] };
        var updated = group.EditEntries(selected, MethodOnly);
        Assert.Equal(group.Entries[1], updated.Entries[1]);
        foreach (int i in new[] { 0, 2 })
            Assert.Equal(group.Entries[i] with { Method = Fixed.Method, Parameters = Fixed.Parameters }, updated.Entries[i]);
        Assert.Equal(Method.HmacSha256, group.Entries[2].Method);
        Assert.Same(updated, updated.EditEntries(updated.Entries, new(Rule.Unset, false, false)));
    }

    [Fact]
    public void StaleDuplicateAndInvalidEditsFailWithoutPartialUpdates()
    {
        var layout = Template();
        var group = Dictionary();
        var a = group.Entries[0];
        var b = group.Entries[1];
        var invalid = new RuleEdit(new(Method.FixedValue, new()), true, true);
        Assert.Throws<UserError>(() => layout.EditColumns([0, 4], MethodOnly));
        Assert.Throws<UserError>(() => layout.EditColumns([0, 0], MethodOnly));
        Assert.Throws<UserError>(() => layout.EditColumns([], MethodOnly));
        Assert.Throws<UserError>(() => layout.EditColumns([0, 1], invalid));
        Assert.Throws<UserError>(() => group.EditEntries([a, b with { Reason = "差し替え" }], MethodOnly));
        Assert.Throws<UserError>(() => group.EditEntries([a, a], MethodOnly));
        Assert.Throws<UserError>(() => group.EditEntries([], MethodOnly));
        Assert.Throws<UserError>(() => group.EditEntries([a, b], invalid));
        Assert.Throws<UserError>(() => group.EditEntries([a, b], new(Rule.Unset, true, false)));
        Assert.Equal(Template().Columns, layout.Columns);
        Assert.Equal(Dictionary().Entries, group.Entries);
    }

    [Fact]
    public void MaskedOnlyExcludesKeepBeforeResolvingConflictsAndRetainsSourceNumbers()
    {
        var group = Dictionary();
        Assignment[] input =
        [
            new("保持", Keep, Origin.Manual),
            new("同名", Keep, Origin.Manual),
            new("同名", Fixed, Origin.Approved),
            new("未確定", Blank, Origin.Candidate),
            new("未設定", Rule.Unset, Origin.New),
            new("追加", Keep, Origin.Manual),
            new("追加", Blank, Origin.Manual),
            new("同名の派生", Keep, Origin.Manual)
        ];
        int decisions = 0;
        var updated = group.Merge(input, conflict =>
        {
            decisions++;
            Assert.Equal("同名", conflict.Header);
            Assert.Equal(2, conflict.Options.Length);
            Assert.Contains("CSV 3 列目", conflict.Options[1].Source);
            return 1;
        }, maskedOnly: true)!;
        Assert.Equal(1, decisions);
        Assert.Equal(4, updated.Entries.Length);
        Assert.Equal(Fixed, updated.Entries[0].ToRule());
        Assert.Equal(group.Entries[1..], updated.Entries[1..3]);
        Assert.Equal("追加", updated.Entries[3].Header);
        Assert.Equal(Blank, updated.Entries[3].ToRule());
        Assert.Null(group.Merge(input, _ => null, maskedOnly: true));
        Assert.Same(group, group.Merge([input[0], input[3], input[4], input[7]], _ => throw new Exception(), true));
        Assert.Equal(Keep, group.Merge([input[0]], _ => throw new Exception())!.Entries[^1].ToRule());
    }

    [Theory]
    [InlineData(CsvEncoding.Cp932)]
    [InlineData(CsvEncoding.Utf8)]
    [InlineData(CsvEncoding.Utf8Bom)]
    public void SparseProjectionReadsOnlyRequestedColumnsAcrossPages(CsvEncoding encoding)
    {
        string path = FileAt("sparse.csv");
        using (var writer = new StreamWriter(path, false, CsvService.GetEncoding(encoding)))
        {
            writer.WriteLine("A,B,C,D,E,F,G");
            for (int i = 1; i <= 601; i++)
                writer.WriteLine($"{i},\"a,b\",\"表\"\"{i}\r\nｻﾝﾌﾟﾙ\",d,e,,最終{i}");
        }
        var preview = CsvService.Inspect(path, encoding, 1);
        var reader = new CsvWindowReader(preview);
        int[] selected = [0, 2, 5, 6];
        var result = reader.ReadColumns(1, 601, selected, (number, cells) =>
        {
            selected[0] = 1; // The request snapshots the original indices.
            Assert.Equal([number.ToString(), $"表\"{number}\r\nｻﾝﾌﾟﾙ", "", $"最終{number}"], cells);
            return cells[3];
        });
        Assert.Equal("最終601", result[^1]);
        int pages = reader.PageReads;
        Assert.Equal(["最終601", "601"], reader.ReadColumns(601, 1, [6, 0], (_, cells) => cells)[0]);
        Assert.Equal(pages, reader.PageReads);
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.ReadColumns(1, 1, [], (_, cells) => cells));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.ReadColumns(1, 1, [-1], (_, cells) => cells));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.ReadColumns(1, 1, [0, 7], (_, cells) => cells));
        Assert.Single(Directory.GetFiles(Folder));
    }
}
