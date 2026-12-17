using System.Text.Json;
using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.Tests;

public sealed class DictionaryEditingTests : FileTests
{
    private static GroupEntry Entry(string text, HeaderMatch match, string? reason = null, Method method = Method.Blank) =>
        new(text, method, new(), reason, match);
    private static MaskingGroup Dictionary(params GroupEntry[] entries) =>
        MaskingGroup.Create("条件の試験") with { Entries = entries };
    private static RuleChoice? NoConflict(GroupConflict _) => throw new InvalidOperationException("Unexpected conflict");

    [Theory]
    [InlineData("本店顧客番号", "完全")]
    [InlineData("本店顧客登録番号", "長い前方")]
    [InlineData("本店会員番号", "前方")]
    [InlineData("支店顧客番号", "長い後方")]
    [InlineData("支店顧客登録番号", "後方")]
    [InlineData("旧顧客登録番号控", "長い部分")]
    [InlineData("旧顧客番号控", "左の部分")]
    [InlineData("旧番号顧客控", "右の部分")]
    [InlineData("該当なし", null)]
    public void PriorityIsIndependentOfEntryOrder(string header, string? reason)
    {
        GroupEntry[] entries = [
            Entry("番号", HeaderMatch.Contains, "右の部分"),
            Entry("顧客", HeaderMatch.Contains, "左の部分"),
            Entry("顧客登録番号", HeaderMatch.Contains, "長い部分"),
            Entry("番号", HeaderMatch.Suffix, "後方"),
            Entry("顧客番号", HeaderMatch.Suffix, "長い後方"),
            Entry("本店", HeaderMatch.Prefix, "前方"),
            Entry("本店顧客", HeaderMatch.Prefix, "長い前方"),
            Entry("本店顧客番号", HeaderMatch.Exact, "完全", Method.Keep)
        ];
        foreach (var set in new[] { entries, entries.Reverse().ToArray() })
        {
            var group = Dictionary(set);
            var review = group.Review([header]);
            Assert.Equal(reason, review.Hits.SingleOrDefault()?.Entry.Reason);
            Assert.Equal(reason == null ? 0 : 1, review.Summary.Columns);
            Assert.Equal(reason == "完全" ? 1 : 0, review.Summary.Kept);
            var applied = Assert.Single(review.Apply(Mapping.Empty([header]), NoConflict)!);
            Assert.Equal(header, applied.Header);
            Assert.Equal(reason, applied.Rule.Reason);
            Assert.Equal(reason == null ? Origin.Manual : Origin.Group, applied.Origin);
        }
    }

    [Theory]
    [InlineData(HeaderMatch.Exact, "ID")]
    [InlineData(HeaderMatch.Prefix, "ID,ID ,ID明細")]
    [InlineData(HeaderMatch.Suffix, "ID, ID,受注ID")]
    [InlineData(HeaderMatch.Contains, "ID, ID,ID ,ID明細,受注ID,旧ID控")]
    public void MatchIsLiteralOrdinalAndRespectsBoundaries(HeaderMatch mode, string expected)
    {
        var group = Dictionary(Entry("ID", mode));
        string[] headers = ["ID", "id", "ＩＤ", " ID", "ID ", "ID明細", "受注ID", "旧ID控", "I D"];
        Assert.Equal(expected.Split(','), group.Review(headers).Hits.Select(h => h.Header));
        Assert.Empty(Dictionary(Entry(".*", mode)).Review(headers).Hits);
        Assert.Single(Dictionary(Entry("𠮷", mode)).Review(["𠮷", "吉"]).Hits);
    }

    [Fact]
    public void EditingPreservesOrderAndOtherConditionsAndRejectsStaleOrInvalidChanges()
    {
        var exact = Entry("氏名", HeaderMatch.Exact);
        var partial = Entry("氏名", HeaderMatch.Contains, "例外");
        var original = Dictionary(exact, partial);
        var added = original.SaveEntry(Entry("氏名", HeaderMatch.Prefix));
        var edited = new GroupEntry("名前", Method.HmacSha256, new(Hmac: new(HmacFormat.Letters, 20)), "照合", HeaderMatch.Suffix);
        var changed = added.SaveEntry(edited, partial);
        Assert.Equal([exact, edited, added.Entries[2]], changed.Entries);
        Assert.Same(changed, changed.SaveEntry(edited, edited));
        Assert.Equal([edited, added.Entries[2]], changed.RemoveEntry(exact).Entries);
        Assert.Equal([exact, partial], original.Entries);
        Assert.Throws<UserError>(() => original.SaveEntry(exact with { Reason = "重複" }));
        Assert.Throws<UserError>(() => original.SaveEntry(exact, partial));
        Assert.Throws<UserError>(() => changed.SaveEntry(exact, partial));
        Assert.Throws<UserError>(() => changed.RemoveEntry(partial));
        Assert.Throws<UserError>(() => original.SaveEntry(Entry(" ", HeaderMatch.Prefix)));
        Assert.Throws<UserError>(() => original.SaveEntry(Entry(new string('あ', 1025), HeaderMatch.Contains)));
        Assert.Throws<UserError>(() => original.SaveEntry(Entry("項目", (HeaderMatch)42)));
        Assert.Throws<UserError>(() => original.SaveEntry(Entry("項目", HeaderMatch.Suffix, method: Method.Unset)));
        Assert.Throws<UserError>(() => original.SaveEntry(Entry("項目", HeaderMatch.Exact, method: Method.FixedValue)));
    }

    [Fact]
    public void LegacyJsonDoesNotChangeAndPatternJsonRoundTripsWithStrictEnums()
    {
        var store = new GroupStore(Folder);
        var original = Dictionary(Entry("社員", HeaderMatch.Exact));
        store.Save(original);
        var file = FileAt(original.Name + GroupStore.Extension);
        Assert.DoesNotContain("\"match\"", File.ReadAllText(file));
        var read = store.Read(original.Name);
        Assert.Equal(HeaderMatch.Exact, Assert.Single(read.Entries).Match);
        Assert.Empty(read.Review(["社員番号"]).Hits);
        var multi = read.SaveEntry(Entry("社員", HeaderMatch.Prefix)).SaveEntry(Entry("社員", HeaderMatch.Suffix))
            .SaveEntry(new("社員", Method.HmacSha256, new(Hmac: new(HmacFormat.Digits, 16)), "照合", HeaderMatch.Contains));
        store.Save(multi, read);
        Assert.Throws<UserError>(() => store.Save(original.SaveEntry(Entry("部署", HeaderMatch.Suffix)), read));
        var path = FileAt("export.json");
        store.Export(multi, new(path), false);
        string text = File.ReadAllText(path);
        var result = GroupStore.Import(path);
        Assert.Equal(multi.Entries, result.Entries);
        Assert.Equal(multi.Entries, store.Read(read.Name).Entries);
        Assert.Equal(4, result.Review(["社員", "社員番号", "元社員", "旧社員名"]).Hits.Count);
        using var doc = JsonDocument.Parse(text);
        Assert.False(doc.RootElement.GetProperty("entries")[0].TryGetProperty("match", out _));
        foreach (var invalid in new[] { "\"Unknown\"", "\"prefix\"", "\"Exact\"", "null", "1", "\"Prefix\", \"match\": \"Suffix\"" })
        {
            var broken = text.Replace("\"Prefix\"", invalid);
            Assert.NotEqual(text, broken);
            File.WriteAllText(path, broken);
            Assert.Throws<UserError>(() => GroupStore.Import(path));
        }
    }

    [Fact]
    public void MaximumDictionaryAndWideCsvResolveWithoutChangingTheSource()
    {
        var modes = Enum.GetValues<HeaderMatch>();
        var entries = Enumerable.Range(0, 50000).Select(i => Entry($"項目{i:D5}", modes[i % 4])).ToArray();
        var group = Dictionary(entries);
        var headers = entries.TakeLast(Layout.MaxColumns).Select(e => e.Match switch
        {
            HeaderMatch.Prefix => e.Header + "明細",
            HeaderMatch.Suffix => "旧" + e.Header,
            HeaderMatch.Contains => "旧" + e.Header + "明細",
            _ => e.Header
        }).ToArray();
        var review = group.Review(headers);
        Assert.Equal(entries.TakeLast(Layout.MaxColumns), review.Hits.Select(h => h.Entry));
        var plan = review.Apply(Mapping.Empty(headers), NoConflict)!;
        Assert.All(plan, a => Assert.Equal(Origin.Group, a.Origin));
        Assert.Same(group, group.Merge(plan, NoConflict));
        Assert.Throws<UserError>(() => group.SaveEntry(Entry("上限超過", HeaderMatch.Contains)));
        Assert.Equal(50000, group.Entries.Length);
    }

    [Fact]
    public void OnePatternHandlesDuplicateColumnsButReviewNeverAppliesToDifferentHeaders()
    {
        var group = Dictionary(Entry("氏名", HeaderMatch.Contains), Entry("姓", HeaderMatch.Prefix, method: Method.Keep));
        string[] headers = ["旧氏名", "旧氏名", "姓氏名", "連絡先"];
        var review = group.Review(headers);
        Assert.Equal(new GroupMatch(3, 1, 2), review.Summary);
        Assert.Equal([1, 2, 3], review.Hits.Select(h => h.Column));
        Assert.Throws<UserError>(() => review.Apply(Mapping.Empty(headers.Reverse()), NoConflict));
        var original = Mapping.Empty(headers);
        int count = 0;
        Assert.Null(review.Apply(original, conflict =>
        {
            Assert.Equal(HeaderMatch.Contains, conflict.Options[1].Condition!.Match);
            return ++count == 1 ? new RuleChoice(1) : null;
        }));
        Assert.Equal(2, count);
        Assert.All(original, a => Assert.Equal(Rule.Unset, a.Rule));
        Assert.Equal([Method.Blank, Method.Blank, Method.Keep, Method.Unset],
            review.Apply(original, _ => new(1, true))!.Select(a => a.Rule.Method));
    }

    [Fact]
    public void CsvUpdatesOnlyCreateExactOverridesForChangedRules()
    {
        var broad = Entry("番号", HeaderMatch.Suffix, "共通");
        var group = Dictionary(broad);
        var plan = group.Apply(Mapping.Empty(["番号", "社員番号", "注文番号"]), NoConflict)!;
        Assert.Same(group, group.Merge(plan, NoConflict));
        plan[1] = plan[1] with { Rule = new(Method.Keep, new(), "照合") };
        plan[2] = plan[2] with { Rule = broad.ToRule() with { Reason = "別の理由" } };
        Assert.Null(group.Merge(plan, _ => null));
        Assert.Same(group, group.Merge(plan, _ => new(0, true)));
        var result = group.Merge(plan, change =>
        {
            Assert.Equal(broad, change.Options[0].Condition);
            Assert.Contains("完全一致", change.Options[1].Source);
            return new(1, true);
        })!;
        Assert.Equal(broad, result.Entries[0]);
        Assert.Equal([HeaderMatch.Suffix, HeaderMatch.Exact, HeaderMatch.Exact], result.Entries.Select(e => e.Match));
        Assert.Equal(plan.Select(a => a.Rule), result.Apply(Mapping.Empty(plan.Select(a => a.Header)), NoConflict)!.Select(a => a.Rule));
        Assert.Equal(broad, Assert.Single(result.Review(["商品番号"]).Hits).Entry);
        var manual = new Assignment("番号", new(Method.Keep, new()), Origin.Manual);
        var sameText = result.Merge([manual], _ => 1)!;
        Assert.Equal(broad, sameText.Entries[0]);
        Assert.Equal(HeaderMatch.Exact, sameText.Entries[^1].Match);
        Assert.Same(sameText, sameText.Merge([manual], NoConflict));
        Assert.Equal(broad, Assert.Single(group.Entries));
    }
}
