using StandardCsvAnonymize.Core;
using StandardCsvAnonymize.Infrastructure;

namespace StandardCsvAnonymize.Tests;

public class AdvancedRulesTests : FileTests
{
    [Theory]
    [InlineData("356,780円", 2, Rounding.Down, "350,000円")]
    [InlineData("58歳", 1, Rounding.Down, "50歳")]
    [InlineData("58歳", 1, Rounding.Up, "60歳")]
    [InlineData("約５５歳／３２歳", 1, Rounding.Nearest, "約６０歳／３０歳")]
    [InlineData("￥９９９，００１", 3, Rounding.Up, "￥１，０００，０００")]
    [InlineData("999万円", 1, Rounding.Nearest, "1000万円")]
    [InlineData("-58", 1, Rounding.Up, "-50")]
    [InlineData("-51", 1, Rounding.Down, "-60")]
    [InlineData("-55", 1, Rounding.Nearest, "-60")]
    [InlineData("0001201", 2, Rounding.Down, "0001200")]
    [InlineData("0.00995%", 2, Rounding.Nearest, "0.01000%")]
    [InlineData("9.5", 1, Rounding.Nearest, "10.0")]
    [InlineData("10.00", 1, Rounding.Up, "10.00")]
    [InlineData("1・0・対象外", 1, Rounding.Up, "1・0・対象外")]
    [InlineData("1234567890123456789012345678901", 2, Rounding.Down, "1200000000000000000000000000000")]
    public void Numbers(string value, int digits, Rounding mode, string expected)
    {
        var rule = new Rule(Method.RoundNumber, new(Digits: digits, Rounding: mode)).Compile();
        Assert.Equal(expected, rule(value));
        Assert.Equal("", rule(""));
        Assert.Throws<UserError>(() => rule("12,34円"));
    }

    [Theory]
    [InlineData("2024/02/29", DateUnit.Year, "2024/01/01")]
    [InlineData("2024-02-29T15:01:03.900+09:00", DateUnit.Month, "2024-02-01")]
    [InlineData("２０２４年２月２９日", DateUnit.Month, "2024年2月1日")]
    [InlineData("2024.2.29 9:00", DateUnit.Day, "2024.02.29")]
    [InlineData("20011231", DateUnit.Year, "20010101")]
    [InlineData("", DateUnit.Year, "")]
    public void Dates(string value, DateUnit unit, string expected)
    {
        var rule = new Rule(Method.RoundDate, new(DateUnit: unit)).Compile();
        Assert.Equal(expected, rule(value));
        Assert.Throws<UserError>(() => rule("2023-02-29"));
        Assert.Throws<UserError>(() => rule("2021/03/04 28:00"));
    }

    [Theory]
    [InlineData("〒100-0001 東京都 千代田区 千代田1-1", "東京都千代田区")]
    [InlineData("千葉県市川市八幡3", "千葉県市川市")]
    [InlineData("三重県四日市市諏訪町", "三重県四日市市")]
    [InlineData("横浜市中区山下町", "横浜市中区")]
    [InlineData("京都府京都市中京区寺町", "京都府京都市中京区")]
    [InlineData("北海道上川郡鷹栖町北野", "北海道上川郡鷹栖町")]
    [InlineData("北海道鷹栖町北野", "北海道鷹栖町")]
    [InlineData("東京都", "東京都")]
    [InlineData("", "")]
    public void Addresses(string value, string expected)
    {
        var city = new Rule(Method.TrimAddress, new(AddressLevel: AddressLevel.Municipality)).Compile();
        var pref = new Rule(Method.TrimAddress, new(AddressLevel: AddressLevel.Prefecture)).Compile();
        Assert.Equal(expected, city(value));
        Assert.Equal("京都府", pref("京都府京都市中京区寺町"));
        Assert.Throws<UserError>(() => city("未知市番地123"));
        Assert.Throws<UserError>(() => pref("横浜市"));
    }

    [Fact]
    public void RegexHasCapturesAndBoundedExecution()
    {
        var convert = new Rule(Method.RegexReplace, new(Pattern: @"(?<area>\d+)-\d+-(\d+)", Replacement: "$" + "{area}-***-$1")).Compile();
        Assert.Equal("03-***-56 06-***-78", convert("03-12-56 06-34-78"));
        Assert.Equal("", new Rule(Method.RegexReplace, new(Pattern: ".", Replacement: "")).Compile()("abc"));
        var expand = new Rule(Method.RegexReplace, new(Pattern: "a", Replacement: new string('x', 1024))).Compile();
        Assert.Throws<UserError>(() => expand(new string('a', 2048)));
        var slow = new Rule(Method.RegexReplace, new(Pattern: @"^(a+)+$", Replacement: "")).Compile();
        Assert.Throws<UserError>(() => slow(new string('a', 3000) + "!"));
    }

    [Fact]
    public void RejectMissingAndUnrelatedParameters()
    {
        foreach (var rule in new Rule[]
        {
            new(Method.RegexReplace, new(Pattern: "[", Replacement: "")),
            new(Method.RegexReplace, new(Pattern: "a")),
            new(Method.RoundDate, new(DateUnit: (DateUnit)28)),
            new(Method.TrimAddress, new()),
            new(Method.RoundNumber, new(Digits: 0, Rounding: Rounding.Down)),
            new(Method.HmacSha256, new(Value: "do not persist"))
        }) Assert.NotNull(rule.Error);
        Assert.Throws<UserError>(() => new Rule(Method.HmacSha256, new()).Compile());
    }

    [Fact]
    public void HmacUses256BitsCanBeRestoredAndExpires()
    {
        using var key = new SessionKey();
        using var other = new SessionKey();
        Assert.True(SessionKey.IsValid(key.Reveal()));
        Assert.NotEqual(key.Hash("001"), other.Hash("001"));
        Assert.NotEqual(key.Hash("001"), key.Hash("1"));
        Assert.Equal("", key.Hash(""));
        var saved = key.Reveal();
        Assert.Throws<UserError>(() => key.Restore(saved + "1"));
        Assert.Throws<UserError>(() => key.Restore(new string('x', 64)));
        Assert.Equal(saved, key.Reveal());
        other.Restore(saved.ToUpperInvariant());
        Assert.Equal(key.Hash("職員０１"), other.Hash("職員０１"));
        // RFC 4231 case 1, padded with zeros to our 32-byte key length.
        key.Restore(string.Concat(Enumerable.Repeat("0b", 20)) + new string('0', 24));
        Assert.Equal("b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7", key.Hash("Hi There"));
        var transform = new Rule(Method.HmacSha256, new()).Compile(key);
        key.Dispose();
        Assert.Throws<ObjectDisposedException>(() => transform("test"));
        Assert.Throws<ObjectDisposedException>(key.Reveal);
    }

    [Fact]
    public void AdvancedLayoutRoundTripsAndMatchesAcrossFilesWithoutPersistingKey()
    {
        using var key = new SessionKey();
        string[] headers = ["職員番号", "所属", "誕生日", "住所", "金額"];
        Rule[] rules = [new(Method.HmacSha256, new()), new(Method.RegexReplace, new(Pattern: "課.*", Replacement: "課")),
            new(Method.RoundDate, new(DateUnit: DateUnit.Year)), new(Method.TrimAddress, new(AddressLevel: AddressLevel.Prefecture)),
            new(Method.RoundNumber, new(Digits: 2, Rounding: Rounding.Down))];
        var assignments = headers.Select((h, i) => new Assignment(h, rules[i], Origin.Manual)).ToArray();
        new LayoutStore(Folder).Export(Mapping.Create("人事", headers, assignments), new(FileAt("layout.json")), false);
        Assert.DoesNotContain(key.Reveal(), File.ReadAllText(FileAt("layout.json")));
        var restored = Mapping.Apply(LayoutStore.Import(FileAt("layout.json")), headers);
        Assert.Equal(rules, restored.Select(a => a.Rule));
        for (int i = 1; i <= 2; i++)
        {
            File.WriteAllText(FileAt($"in{i}.csv"), string.Join(',', headers) + $"\n001,総務課{i},2000/10/10,東京都新宿区,\"356,780円\"");
            var preview = CsvService.Inspect(FileAt($"in{i}.csv"));
            CsvService.Export(preview, restored, new(FileAt($"out{i}.csv")), key: key);
            Assert.Equal([key.Hash("001"), "総務課", "2000/01/01", "東京都", "350,000円"],
                CsvService.Inspect(FileAt($"out{i}.csv")).Sample.Single());
        }
    }

    [Fact]
    public void ConversionErrorNeverLeaksInputOrCommitsPartialOutput()
    {
        File.WriteAllText(FileAt("in.csv"), "日付\n20240228\nSECRET_INPUT");
        File.WriteAllText(FileAt("out.csv"), "original");
        var preview = CsvService.Inspect(FileAt("in.csv"), sampleSize: 1);
        var error = Assert.Throws<UserError>(() => CsvService.Export(preview,
            [new("日付", new(Method.RoundDate, new(DateUnit: DateUnit.Month)), Origin.Manual)], new(FileAt("out.csv")), true));
        Assert.DoesNotContain("SECRET_INPUT", error.Message);
        Assert.Contains("3 レコード目", error.Message);
        Assert.Equal("original", File.ReadAllText(FileAt("out.csv")));
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp"));
    }
}
