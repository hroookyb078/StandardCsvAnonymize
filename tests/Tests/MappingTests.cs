using StandardCsvAnonymize.Core;

namespace StandardCsvAnonymize.Tests;

public class MappingTests
{
    private static readonly Rule Keep = new(Method.Keep, new());
    private static readonly Rule Fixed = new(Method.FixedValue, new(Value: "dummy"));

    [Fact]
    public void TransformationsAreStringBased()
    {
        Assert.Equal("00000123456789012345", Keep.Compile()("00000123456789012345"));
        Assert.Equal("", new Rule(Method.Blank, new()).Compile()("氏名"));
        Assert.Equal("dummy", Fixed.Compile()("a"));
        Assert.Equal("", Fixed.Compile()(""));
        Assert.Equal("2000/02/29", new Rule(Method.FixedDate, new(Value: "2000/02/29", ReplaceEmpty: true)).Compile()(""));
        Assert.Equal("000-0Ａ0", new Rule(Method.ReplaceDigits, new("0")).Compile()("０9２-𝟞Ａ2"));
        Assert.Equal("＊＊＊", new Rule(Method.MaskCharacters, new("＊")).Compile()("か\u3099👨‍👨‍👧‍👦A"));
        var partial = new Rule(Method.Partial, new("*", Prefix: 4, Suffix: 5)).Compile();
        Assert.Equal("090-****-5678", partial("090-1234-5678"));
        Assert.Equal("*********", partial("123456789"));
        Assert.Equal("**", partial("😀X"));
        Assert.Equal("", partial(""));
    }

    [Fact]
    public void InvalidAndIrrelevantParametersBlockExecution()
    {
        Rule[] rules = [Rule.Unset, new(Method.MaskCharacters, new("aa")), new(Method.Partial, new("*")),
            new(Method.FixedDate, new(Value: "2025/02/29")), new(Method.Keep, new("!")),
            new(Method.Partial, new("a", Prefix: -1, Suffix: 0)), new(Method.FixedValue, new(Value: "")),
            new(Method.ReplaceDigits, new("\t")), new((Method)42, new())];
        foreach (var rule in rules) Assert.Throws<UserError>(() => rule.Compile());
    }

    [Fact]
    public void ExactMatchUsesOrderedHeadersIncludingDuplicates()
    {
        string[] h = ["ab", "c", "c"];
        Assignment[] original = [new("ab", Fixed, Origin.Manual), new("c", Keep, Origin.Manual), new("c", Fixed, Origin.Manual)];
        var layout = Mapping.Create("例", h, original);
        Assert.True(layout.Matches(h));
        Assert.False(layout.Matches(["a", "bc", "c"]));
        Assert.False(layout.Matches(["c", "ab", "c"]));
        Assert.False(layout.Matches(["ab", "c"]));
        Assert.Equal(original.Select(a => a.Rule), Mapping.Apply(layout, h).Select(a => a.Rule));
    }

    [Fact]
    public void TemplateRequiresApprovalAndManualConflictResolution()
    {
        string[] h = ["氏名", "住所", "住所", "TEL", "備考"];
        var layout = Mapping.Create("例", h, h.Select(x =>
            new Assignment(x, x == "TEL" ? Keep : Fixed, Origin.Manual)).ToArray());
        string[] updated = ["住所", "TEL", "氏名", "氏名", "tel", "TEL ", "ＴＥＬ"];
        var plan = Mapping.Apply(layout, updated);
        Assert.Equal(updated, plan.Select(a => a.Header));
        Assert.Equal([Origin.Conflict, Origin.Candidate, Origin.Conflict, Origin.Conflict, Origin.New, Origin.New, Origin.New],
            plan.Select(a => a.Origin));
        Assert.All(plan.Where(a => a.Origin != Origin.Candidate), a => Assert.Equal(Rule.Unset, a.Rule));
        var unique = Mapping.Apply(layout, ["TEL", "備考"]);
        Assert.Equal(Keep, unique[0].Rule);
        Assert.Equal(Fixed, unique[1].Rule);
        Assert.Throws<UserError>(() => Mapping.Validate(["TEL", "備考"], unique));
        Mapping.Validate(["TEL", "備考"], unique.Select(a => a.Approve()).ToArray());
    }
}
